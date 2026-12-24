using System.Text.RegularExpressions;
using Aidw.Api.Auth;
using Aidw.Domain.Policy;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.EntityFrameworkCore;

namespace Aidw.Api.Endpoints;

public sealed record MembershipDto(Guid ProjectId, string Key, string Name, string Status, string? Role);
public sealed record MeDto(Guid Id, string Login, string? Name, string PlatformRole, IReadOnlyList<MembershipDto> Projects);
public sealed record CreateProjectRequest(string Key, string Name);

public static partial class PlatformEndpoints
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,58}[a-z0-9]$")]
    private static partial Regex ProjectKey();

    public static void MapPlatformEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        api.MapGet("/me", async (HttpContext http, PlatformQueries platform, CancellationToken ct) =>
        {
            var user = await CurrentUser.LoadAsync(http);
            if (user is null) return Results.Unauthorized();
            var memberships = await platform.MembershipsAsync(user.Id, ct);
            return Results.Ok(new MeDto(user.Id, user.Login, user.Name, user.PlatformRole.ToString(),
                memberships.Select(m => new MembershipDto(m.Project.Value, m.Key, m.Name, m.Status, m.Role)).ToList()));
        });

        // Members see their projects; platform Admins see every project, with their role where they have one.
        api.MapGet("/projects", async (HttpContext http, PlatformQueries platform, AidwDbContext db, CancellationToken ct) =>
        {
            var user = await CurrentUser.LoadAsync(http);
            if (user is null) return Results.Unauthorized();
            var memberships = await platform.MembershipsAsync(user.Id, ct);
            if (!user.IsAdmin)
                return Results.Ok(memberships.Select(m => new MembershipDto(m.Project.Value, m.Key, m.Name, m.Status, m.Role)));

            var roles = memberships.ToDictionary(m => m.Project, m => m.Role);
            var all = await db.Projects.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
            return Results.Ok(all.Select(p => new MembershipDto(p.Id.Value, p.Key, p.Name, p.Status.ToString(), roles.GetValueOrDefault(p.Id))));
        });

        api.MapPost("/projects", async (CreateProjectRequest req, HttpContext http, AidwDbContext db, IProjectScope scope,
            AuditWriter audit, IPolicyEngine policy, CancellationToken ct) =>
        {
            var user = await CurrentUser.LoadAsync(http);
            if (user is null) return Results.Unauthorized();
            var decision = policy.Evaluate(user.IsAdmin ? ActorKind.PlatformAdmin : ActorKind.Owner, PolicyAction.CreateProject, PolicyContext.Empty);
            if (!decision.IsAllowed) return Results.Problem(statusCode: 403, title: "Not allowed", detail: decision.Detail);

            var key = req.Key.Trim().ToLowerInvariant();
            if (!ProjectKey().IsMatch(key))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["key"] = ["Use 3-60 lowercase letters, digits and dashes."] });
            if (string.IsNullOrWhiteSpace(req.Name))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required."] });
            if (await db.Projects.AnyAsync(p => p.Key == key, ct))
                return Results.Conflict(new { error = $"A project with key '{key}' already exists." });

            var project = new Project { Key = key, Name = req.Name.Trim(), CreatedBy = user.Id };

            // Platform chain: the project's creation.
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                db.Projects.Add(project);
                await audit.AppendAsync(new AuditEntry("User", user.Login, "project.create", $"project:{project.Id}", Detail: key), ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }

            // Project chain: its settings and first Owner.
            scope.Enter(project.Id);
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                db.ProjectSettingRows.Add(new ProjectSettingsRow { ProjectId = project.Id });
                db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = user.Id, Role = ProjectRole.Owner, AddedBy = user.Id });
                await audit.AppendAsync(new AuditEntry("User", user.Login, "project.init", $"project:{project.Id}", Detail: "settings + owner"), ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }

            return Results.Created($"/api/projects/{project.Id}",
                new MembershipDto(project.Id.Value, project.Key, project.Name, project.Status.ToString(), ProjectRole.Owner.ToString()));
        });
    }
}
