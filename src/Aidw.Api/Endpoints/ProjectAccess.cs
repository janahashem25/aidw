using Aidw.Api.Auth;
using Aidw.Domain.Policy;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aidw.Api.Endpoints;

/// <summary>The caller's access to the project in the route, resolved once per request by <see cref="ProjectAccessFilter"/>.</summary>
public sealed record ProjectAccess(ProjectId ProjectId, CurrentUser User, ProjectRole? Role)
{
    public ActorKind Actor => Role switch
    {
        ProjectRole.Owner => ActorKind.Owner,
        ProjectRole.Viewer => ActorKind.Viewer,
        _ => User.IsAdmin ? ActorKind.PlatformAdmin : ActorKind.Viewer,
    };

    public string ActorLabel => $"user:{User.Login}";

    public PolicyContext Context(ProjectId? resource = null) => new() { ScopeProjectId = ProjectId, ResourceProjectId = resource ?? ProjectId };

    public static ProjectAccess From(HttpContext http) =>
        (ProjectAccess)(http.Items[typeof(ProjectAccess)] ?? throw new InvalidOperationException("ProjectAccessFilter did not run."));
}

/// <summary>Marks an endpoint a platform Admin may use in a project they are not a member of (member and settings management).</summary>
public sealed class AllowPlatformAdminAttribute : Attribute;

/// <summary>
/// Project isolation layer 1. Resolves the project from the route, enters the request's project scope,
/// and answers 404 to anyone who is not a member, so the project's existence is not revealed.
/// </summary>
public sealed class ProjectAccessFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var user = await CurrentUser.LoadAsync(http);
        if (user is null) return TypedResults.Unauthorized();

        if (!Guid.TryParse(http.GetRouteValue("projectId")?.ToString(), out var raw)) return TypedResults.NotFound();
        var projectId = new ProjectId(raw);

        var db = http.RequestServices.GetRequiredService<AidwDbContext>();
        var project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(p => p.Id == projectId, http.RequestAborted);
        if (project is null) return TypedResults.NotFound();

        http.RequestServices.GetRequiredService<IProjectScope>().Enter(projectId);
        var member = await db.ProjectMembers.AsNoTracking().SingleOrDefaultAsync(m => m.UserId == user.Id, http.RequestAborted);

        var adminAllowed = user.IsAdmin && http.GetEndpoint()?.Metadata.GetMetadata<AllowPlatformAdminAttribute>() is not null;
        if (member is null && !adminAllowed) return TypedResults.NotFound();

        http.Items[typeof(ProjectAccess)] = new ProjectAccess(projectId, user, member?.Role);
        return await next(context);
    }
}

public static class PolicyResults
{
    /// <summary>Returns a 403 problem when the policy does not allow the action, or null when it does.</summary>
    public static IResult? Check(this IPolicyEngine policy, ProjectAccess access, PolicyAction action, PolicyContext? context = null)
    {
        var d = policy.Evaluate(access.Actor, action, context ?? access.Context());
        return d.IsAllowed
            ? null
            : TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Not allowed", detail: d.Detail ?? $"Rule {d.Rule}.");
    }
}
