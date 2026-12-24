using Aidw.Domain.Policy;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Ai;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.EntityFrameworkCore;

namespace Aidw.Api.Endpoints;

public sealed record MemberDto(Guid UserId, string Login, string? Name, string Role, DateTimeOffset AddedAt);
public sealed record AddMemberRequest(string Login, ProjectRole Role);
public sealed record UsageDto(DateOnly Month, long TokensIn, long TokensOut, decimal CostUsd, decimal MonthlyBudgetUsd);
public sealed record RepositoryDto(Guid Id, long InstallationId, long GitHubRepositoryId, string Owner, string Name, string DefaultBranch, bool IsBenchmarkFixture);
public sealed record ConnectRepositoryRequest(long InstallationId, long GitHubRepositoryId, string Owner, string Name, string? DefaultBranch, bool IsBenchmarkFixture);
public sealed record AuditEventDto(long Seq, DateTimeOffset At, string ActorType, string? ActorId, string Action, string? Target, string? Decision, string? PolicyRule, string? Detail, string Hash);
public sealed record AuditPageDto(IReadOnlyList<AuditEventDto> Events, bool ChainVerified, long? FirstBrokenSeq);

/// <summary>Project-level endpoints. Every route is under /api/projects/{projectId} and passes through <see cref="ProjectAccessFilter"/>.</summary>
public static class ProjectEndpoints
{
    public static RouteGroupBuilder MapProjectGroup(this IEndpointRouteBuilder app) =>
        app.MapGroup("/api/projects/{projectId:guid}")
            .RequireAuthorization()
            .AddEndpointFilter<ProjectAccessFilter>();

    public static void MapProjectEndpoints(this RouteGroupBuilder p)
    {
        // ---- Members ----
        p.MapGet("/members", async (AidwDbContext db, CancellationToken ct) =>
        {
            var members = await (
                from m in db.ProjectMembers.AsNoTracking()
                join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                orderby u.Login
                select new MemberDto(u.Id, u.Login, u.Name, m.Role.ToString(), m.AddedAt)).ToListAsync(ct);
            return Results.Ok(members);
        }).WithMetadata(new AllowPlatformAdminAttribute());

        p.MapPost("/members", async (AddMemberRequest req, HttpContext http, AidwDbContext db, AuditWriter audit, IPolicyEngine policy, IEventPublisher events, CancellationToken ct) =>
        {
            var access = ProjectAccess.From(http);
            if (policy.Check(access, PolicyAction.ManageMembers) is { } denied) return denied;

            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Login == req.Login && u.IsAllowed, ct);
            if (user is null)
                return Results.NotFound(new { error = $"No allowed user '{req.Login}'. They must be on the sign-in allowlist and sign in once." });

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var member = await db.ProjectMembers.SingleOrDefaultAsync(m => m.UserId == user.Id, ct);
            var roleChanged = member is not null && member.Role != req.Role;
            if (member is null)
                db.ProjectMembers.Add(new ProjectMember { ProjectId = access.ProjectId, UserId = user.Id, Role = req.Role, AddedBy = access.User.Id });
            else
                member.Role = req.Role;
            await audit.AppendAsync(new AuditEntry("User", access.User.Login, "member.set", $"user:{user.Login}", Detail: req.Role.ToString()), ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            // A role change removes the user's live connections from this project's group; the client rejoins, which re-checks access.
            if (roleChanged)
                await events.PublishAsync(TaskEvent.Membership(access.ProjectId.Value, user.Id, "RoleChanged"), ct);
            return Results.NoContent();
        }).WithMetadata(new AllowPlatformAdminAttribute());

        p.MapDelete("/members/{userId:guid}", async (Guid userId, HttpContext http, AidwDbContext db, AuditWriter audit, IPolicyEngine policy, IEventPublisher events, CancellationToken ct) =>
        {
            var access = ProjectAccess.From(http);
            if (policy.Check(access, PolicyAction.ManageMembers) is { } denied) return denied;

            var member = await db.ProjectMembers.SingleOrDefaultAsync(m => m.UserId == userId, ct);
            if (member is null) return Results.NotFound();
            if (member.Role == ProjectRole.Owner && await db.ProjectMembers.CountAsync(m => m.Role == ProjectRole.Owner, ct) == 1)
                return Results.Conflict(new { error = "A project needs at least one Owner." });

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.ProjectMembers.Remove(member);
            await audit.AppendAsync(new AuditEntry("User", access.User.Login, "member.remove", $"user:{userId}"), ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            // Live SignalR connections of the removed user stop receiving this project's events immediately.
            await events.PublishAsync(TaskEvent.Membership(access.ProjectId.Value, userId, "Removed"), ct);
            return Results.NoContent();
        }).WithMetadata(new AllowPlatformAdminAttribute());

        // ---- Settings and usage ----
        p.MapGet("/settings", async (AidwDbContext db, CancellationToken ct) =>
            Results.Ok((await db.ProjectSettingRows.AsNoTracking().SingleAsync(ct)).Settings))
            .WithMetadata(new AllowPlatformAdminAttribute());

        p.MapPut("/settings", async (ProjectSettings settings, HttpContext http, AidwDbContext db, AuditWriter audit, IPolicyEngine policy, CancellationToken ct) =>
        {
            var access = ProjectAccess.From(http);
            if (policy.Check(access, PolicyAction.ConfigureProject) is { } denied) return denied;

            var errors = new Dictionary<string, string[]>();
            if (settings.TaskTokenBudget <= 0) errors["taskTokenBudget"] = ["Must be positive."];
            if (settings.TaskCostBudgetUsd <= 0) errors["taskCostBudgetUsd"] = ["Must be positive."];
            if (settings.MonthlyCostBudgetUsd <= 0) errors["monthlyCostBudgetUsd"] = ["Must be positive."];
            if (settings.MaxActiveWorkflows < 1) errors["maxActiveWorkflows"] = ["Must be at least 1."];
            if (settings.MaxConcurrentAiCalls < 1) errors["maxConcurrentAiCalls"] = ["Must be at least 1."];
            if (settings.ApprovalExpiryDays is < 1 or > 90) errors["approvalExpiryDays"] = ["Must be between 1 and 90."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var row = await db.ProjectSettingRows.SingleAsync(ct);
            row.Settings = settings;
            row.Version++;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            await audit.AppendAsync(new AuditEntry("User", access.User.Login, "settings.update", $"project:{access.ProjectId}", Detail: $"version {row.Version}"), ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(row.Settings);
        });

        p.MapGet("/usage", async (AidwDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var month = ModelGateway.MonthOf(clock.GetUtcNow());
            var usage = await db.ProjectUsage.AsNoTracking().SingleOrDefaultAsync(u => u.Month == month, ct);
            var settings = (await db.ProjectSettingRows.AsNoTracking().SingleAsync(ct)).Settings;
            return Results.Ok(new UsageDto(month, usage?.TokensIn ?? 0, usage?.TokensOut ?? 0, usage?.CostUsd ?? 0m, settings.MonthlyCostBudgetUsd));
        });

        // ---- Repository (one per project) ----
        p.MapGet("/repository", async (AidwDbContext db, CancellationToken ct) =>
        {
            var r = await db.Repositories.AsNoTracking().SingleOrDefaultAsync(ct);
            return r is null
                ? Results.NotFound()
                : Results.Ok(new RepositoryDto(r.Id, r.InstallationId, r.GitHubRepositoryId, r.Owner, r.Name, r.DefaultBranch, r.IsBenchmarkFixture));
        });

        // Phase 1 records the connection. Phase 2 verifies it against the GitHub App installation.
        p.MapPost("/repository", async (ConnectRepositoryRequest req, HttpContext http, AidwDbContext db, AuditWriter audit, IPolicyEngine policy, CancellationToken ct) =>
        {
            var access = ProjectAccess.From(http);
            if (policy.Check(access, PolicyAction.ConfigureRepositories) is { } denied) return denied;
            if (await db.Repositories.AnyAsync(ct)) return Results.Conflict(new { error = "This project already has a repository." });

            var repo = new RepositoryRow
            {
                ProjectId = access.ProjectId,
                InstallationId = req.InstallationId,
                GitHubRepositoryId = req.GitHubRepositoryId,
                Owner = req.Owner.Trim(),
                Name = req.Name.Trim(),
                DefaultBranch = string.IsNullOrWhiteSpace(req.DefaultBranch) ? "main" : req.DefaultBranch.Trim(),
                IsBenchmarkFixture = req.IsBenchmarkFixture,
            };

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Repositories.Add(repo);
            await audit.AppendAsync(new AuditEntry("User", access.User.Login, "repository.connect", $"repo:{repo.Owner}/{repo.Name}"), ct);
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException)
            {
                // The unique index on GitHubRepositoryId: a GitHub repository belongs to one project only.
                return Results.Conflict(new { error = "This GitHub repository is already connected to a project." });
            }
            return Results.Created($"/api/projects/{access.ProjectId}/repository",
                new RepositoryDto(repo.Id, repo.InstallationId, repo.GitHubRepositoryId, repo.Owner, repo.Name, repo.DefaultBranch, repo.IsBenchmarkFixture));
        });

        // ---- Audit ----
        p.MapGet("/audit", async (HttpContext http, AidwDbContext db, AuditWriter audit, IPolicyEngine policy, int? take, CancellationToken ct) =>
        {
            var access = ProjectAccess.From(http);
            if (policy.Check(access, PolicyAction.ReadAudit) is { } denied) return denied;

            var events = await db.AuditEvents.AsNoTracking()
                .OrderByDescending(a => a.Seq)
                .Take(Math.Clamp(take ?? 100, 1, 500))
                .Select(a => new AuditEventDto(a.Seq, a.At, a.ActorType, a.ActorId, a.Action, a.Target, a.Decision, a.PolicyRule, a.Detail, a.Hash))
                .ToListAsync(ct);
            var broken = await audit.VerifyChainAsync(ct);
            return Results.Ok(new AuditPageDto(events, broken is null, broken));
        }).WithMetadata(new AllowPlatformAdminAttribute());
    }
}
