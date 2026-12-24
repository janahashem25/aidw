using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Workflow;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace Aidw.IsolationTests;

/// <summary>Live events reach members of their project only, and stop when access ends.</summary>
[Collection(AidwCollection.Name)]
public sealed class SignalRTests(AidwFixture fx)
{
    [Fact]
    public async Task S1_an_unauthenticated_connection_is_refused()
    {
        await using var hub = Build(cookie: null);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => hub.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }

    [Fact]
    public async Task S2_joining_another_project_is_refused()
    {
        await using var client = await ConnectAsync(fx.A.Owner);
        await Assert.ThrowsAsync<HubException>(() => client.Hub.InvokeAsync("JoinProject", fx.B.Id));
    }

    [Fact]
    public async Task S3_events_of_another_project_are_never_received()
    {
        await using var client = await ConnectAsync(fx.A.Owner);
        await client.Hub.InvokeAsync("JoinProject", fx.A.Id);
        await Assert.ThrowsAsync<HubException>(() => client.Hub.InvokeAsync("JoinProject", fx.B.Id));

        var other = await PublishAsync(fx.B.Id);
        var own = await PublishAsync(fx.A.Id);
        await client.WaitForTaskAsync(own);
        await client.AssertNotReceivedAsync(other);
    }

    [Fact]
    public async Task S4_removal_revokes_that_project_immediately_and_no_other()
    {
        var user = await fx.SignInAsync("s4");
        await fx.AddMemberAsync(fx.A, user, ProjectRole.Viewer);
        await fx.AddMemberAsync(fx.B, user, ProjectRole.Viewer);
        await using var client = await ConnectAsync(user);
        await client.Hub.InvokeAsync("JoinProject", fx.A.Id);
        await client.Hub.InvokeAsync("JoinProject", fx.B.Id);
        await client.WaitForTaskAsync(await PublishAsync(fx.A.Id));

        var removed = await fx.A.Owner.Client.DeleteAsync($"/api/projects/{fx.A.Id}/members/{user.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        await client.WaitForRevocationAsync(fx.A.Id);

        var afterRemoval = await PublishAsync(fx.A.Id);
        var stillAllowed = await PublishAsync(fx.B.Id);
        await client.WaitForTaskAsync(stillAllowed);
        await client.AssertNotReceivedAsync(afterRemoval);
        await Assert.ThrowsAsync<HubException>(() => client.Hub.InvokeAsync("JoinProject", fx.A.Id));
    }

    [Fact]
    public async Task S5_a_role_change_revokes_and_rejoining_works()
    {
        var user = await fx.SignInAsync("s5");
        await fx.AddMemberAsync(fx.A, user, ProjectRole.Viewer);
        await using var client = await ConnectAsync(user);
        await client.Hub.InvokeAsync("JoinProject", fx.A.Id);

        await fx.AddMemberAsync(fx.A, user, ProjectRole.Owner);
        await client.WaitForRevocationAsync(fx.A.Id);
        var whileOut = await PublishAsync(fx.A.Id);
        await client.AssertNotReceivedAsync(whileOut);

        await client.Hub.InvokeAsync("JoinProject", fx.A.Id);
        await client.WaitForTaskAsync(await PublishAsync(fx.A.Id));
    }

    private HubConnection Build(string? cookie) => new HubConnectionBuilder()
        .WithUrl(new Uri(fx.Factory.Server.BaseAddress, "/hubs/tasks"), o =>
        {
            o.HttpMessageHandlerFactory = _ => fx.Factory.Server.CreateHandler();
            o.Transports = HttpTransportType.LongPolling; // works with the in-memory test server
            if (cookie is not null) o.Headers["Cookie"] = cookie;
        })
        .Build();

    private async Task<Listener> ConnectAsync(TestUser user)
    {
        var listener = new Listener(Build(user.Cookie));
        await listener.Hub.StartAsync();
        return listener;
    }

    private async Task<Guid> PublishAsync(Guid projectId)
    {
        var marker = Guid.NewGuid();
        await fx.PublishAsync(new TaskEvent("TaskStateChanged", projectId, marker, "Queued"));
        return marker;
    }

    private sealed class Listener : IAsyncDisposable
    {
        private readonly ConcurrentDictionary<Guid, bool> _tasks = new();
        private readonly ConcurrentDictionary<Guid, bool> _revoked = new();

        public HubConnection Hub { get; }

        public Listener(HubConnection hub)
        {
            Hub = hub;
            hub.On<JsonElement>("TaskStateChanged", e => _tasks[e.GetProperty("taskId").GetGuid()] = true);
            hub.On<JsonElement>("ProjectAccessRevoked", e => _revoked[e.GetProperty("projectId").GetGuid()] = true);
        }

        public Task WaitForTaskAsync(Guid taskId) => WaitAsync(() => _tasks.ContainsKey(taskId), "event " + taskId);
        public Task WaitForRevocationAsync(Guid projectId) => WaitAsync(() => _revoked.ContainsKey(projectId), "revocation of " + projectId);

        /// <summary>Gives a wrongly delivered event time to arrive before asserting that it did not.</summary>
        public async Task AssertNotReceivedAsync(Guid taskId)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(750));
            Assert.False(_tasks.ContainsKey(taskId), "Received an event this connection must not see.");
        }

        private static async Task WaitAsync(Func<bool> condition, string what)
        {
            for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(50);
            Assert.True(condition(), "Timed out waiting for " + what);
        }

        public ValueTask DisposeAsync() => Hub.DisposeAsync();
    }
}
