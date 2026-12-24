using System.Text.Json;
using Aidw.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Aidw.Infrastructure.Persistence;

/// <summary>
/// The application database. Project isolation layer 2 lives here: every project-owned entity has a query filter
/// on the current project scope, and reading the scope with no project set throws (fail closed).
/// Layer 3 (composite foreign keys) is configured below; layer 4 (row-level security) is in Sql/rls.sql.
/// </summary>
public sealed class AidwDbContext(DbContextOptions<AidwDbContext> options, IProjectScope scope) : DbContext(options)
{
    public const string Schema = "aidw";

    public DbSet<User> Users => Set<User>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<ProjectSettingsRow> ProjectSettingRows => Set<ProjectSettingsRow>();
    public DbSet<ProjectUsage> ProjectUsage => Set<ProjectUsage>();
    public DbSet<RepositoryRow> Repositories => Set<RepositoryRow>();
    public DbSet<RepoSnapshot> Snapshots => Set<RepoSnapshot>();
    public DbSet<DevTask> Tasks => Set<DevTask>();
    public DbSet<TaskTransition> TaskTransitions => Set<TaskTransition>();
    public DbSet<StepResult> StepResults => Set<StepResult>();
    public DbSet<Artifact> Artifacts => Set<Artifact>();
    public DbSet<Approval> Approvals => Set<Approval>();
    public DbSet<AgentRun> AgentRuns => Set<AgentRun>();
    public DbSet<ToolCall> ToolCalls => Set<ToolCall>();
    public DbSet<SandboxRun> SandboxRuns => Set<SandboxRun>();
    public DbSet<TestResultRow> TestResults => Set<TestResultRow>();
    public DbSet<ReviewFindingRow> ReviewFindings => Set<ReviewFindingRow>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    /// <summary>Used by query filters. Throws when no project scope is set, so a missing scope can never return all projects.</summary>
    public ProjectId CurrentProjectId => scope.Current;

    /// <summary>Audit filter: project chain inside a project scope, platform chain outside one.</summary>
    public ProjectId? CurrentAuditProjectId => scope.HasProject ? scope.Current : null;

    public IProjectScope Scope => scope;

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<ProjectId>().HaveConversion<ProjectIdConverter>();
        b.Properties<DateTimeOffset>().HaveColumnType("timestamptz");

        // Enums are stored as text: readable in SQL and safe when values are added.
        b.Properties<Domain.Workflow.TaskState>().HaveConversion<string>().HaveMaxLength(40);
        b.Properties<Domain.Workflow.EndReason>().HaveConversion<string>().HaveMaxLength(40);
        b.Properties<Domain.Workflow.TaskMode>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<Domain.Workflow.Trigger>().HaveConversion<string>().HaveMaxLength(40);
        b.Properties<Domain.Workflow.ApprovalGate>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<Domain.Policy.ActorKind>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<Domain.Policy.PolicyOutcome>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<Domain.Testing.TestOutcome>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<Domain.Contracts.Severity>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<Domain.Contracts.FindingCategory>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<PlatformRole>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<ProjectRole>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<ProjectStatus>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<SnapshotStatus>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<StepOutcome>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<ArtifactKind>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<ApprovalDecision>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<AgentRunStatus>().HaveConversion<string>().HaveMaxLength(20);
        b.Properties<SandboxRunKind>().HaveConversion<string>().HaveMaxLength(20);
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.HasDefaultSchema(Schema);

        // ---- Platform tables (not project-owned) ----
        m.Entity<User>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.GitHubUserId).IsUnique();
            e.Property(x => x.Login).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(200);
        });

        m.Entity<Project>(e =>
        {
            e.ToTable("projects");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Key).HasMaxLength(60);
            e.Property(x => x.Name).HasMaxLength(200);
        });

        // ---- Project root children ----
        m.Entity<ProjectMember>(e =>
        {
            e.ToTable("project_members");
            e.HasKey(x => new { x.ProjectId, x.UserId });
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.UserId);
        });

        m.Entity<ProjectSettingsRow>(e =>
        {
            e.ToTable("project_settings");
            e.HasKey(x => x.ProjectId);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Settings)
                .HasColumnType("jsonb")
                .HasConversion(
                    v => JsonSerializer.Serialize(v, JsonOptions),
                    s => JsonSerializer.Deserialize<ProjectSettings>(s, JsonOptions) ?? new ProjectSettings(),
                    new ValueComparer<ProjectSettings>(
                        (a, b) => JsonSerializer.Serialize(a, JsonOptions) == JsonSerializer.Serialize(b, JsonOptions),
                        v => JsonSerializer.Serialize(v, JsonOptions).GetHashCode(),
                        v => JsonSerializer.Deserialize<ProjectSettings>(JsonSerializer.Serialize(v, JsonOptions), JsonOptions)!));
        });

        m.Entity<ProjectUsage>(e =>
        {
            e.ToTable("project_usage");
            e.HasKey(x => new { x.ProjectId, x.Month });
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.CostUsd).HasPrecision(14, 6);
        });

        m.Entity<RepositoryRow>(e =>
        {
            e.ToTable("repositories");
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.ProjectId, x.Id });
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
            // A GitHub repository belongs to at most one project, and a project has exactly one repository (D30).
            e.HasIndex(x => x.GitHubRepositoryId).IsUnique();
            e.HasIndex(x => x.ProjectId).IsUnique();
            e.Property(x => x.Owner).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.DefaultBranch).HasMaxLength(200);
        });

        m.Entity<RepoSnapshot>(e =>
        {
            e.ToTable("repo_snapshots");
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.ProjectId, x.Id });
            e.HasOne<RepositoryRow>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.RepositoryId })
                .HasPrincipalKey(r => new { r.ProjectId, r.Id })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.ProjectId, x.RepositoryId, x.CommitSha }).IsUnique();
            e.Property(x => x.CommitSha).HasMaxLength(40);
        });

        // ---- Workflow ----
        m.Entity<DevTask>(e =>
        {
            e.ToTable("dev_tasks");
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.ProjectId, x.Id });
            e.HasOne<RepositoryRow>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.RepositoryId })
                .HasPrincipalKey(r => new { r.ProjectId, r.Id })
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.CostBudgetUsd).HasPrecision(10, 4);
            e.Property(x => x.CostUsedUsd).HasPrecision(10, 4);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.BaseSha).HasMaxLength(40);
            e.Property(x => x.FinalCommitSha).HasMaxLength(40);
            e.Property(x => x.Branch).HasMaxLength(200);
            e.Property(x => x.LeaseOwner).HasMaxLength(200);
            e.Ignore(x => x.Facts);
            e.HasIndex(x => new { x.ProjectId, x.State });
            e.HasIndex(x => new { x.State, x.LeaseExpiresAt });
            e.HasIndex(x => new { x.State, x.StateEnteredAt });
            e.Property(x => x.CreateIdempotencyKey).HasMaxLength(100);
            e.HasIndex(x => new { x.ProjectId, x.CreateIdempotencyKey }).IsUnique();
        });

        ChildOfTask<TaskTransition>(m, "task_transitions", e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Actor).HasMaxLength(200);
            e.HasIndex(x => new { x.ProjectId, x.TaskId, x.At });
        });

        ChildOfTask<StepResult>(m, "step_results", e =>
        {
            e.HasKey(x => x.IdempotencyKey);
            e.Property(x => x.IdempotencyKey).HasMaxLength(200);
            e.Property(x => x.ResultJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.ProjectId, x.TaskId });
        });

        ChildOfTask<Artifact>(m, "artifacts", e =>
        {
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.ProjectId, x.Id });
            e.Property(x => x.ContentHash).HasMaxLength(64);
            e.Property(x => x.ContentJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.ProjectId, x.TaskId, x.Kind, x.Attempt });
        });

        ChildOfTask<Approval>(m, "approvals", e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne<Artifact>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.ArtifactId })
                .HasPrincipalKey(a => new { a.ProjectId, a.Id })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.ArtifactHash).HasMaxLength(64);
            e.Property(x => x.IdempotencyKey).HasMaxLength(100);
            e.HasIndex(x => new { x.ProjectId, x.IdempotencyKey }).IsUnique();
            e.HasIndex(x => new { x.ProjectId, x.TaskId });
        });

        ChildOfTask<AgentRun>(m, "agent_runs", e =>
        {
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.ProjectId, x.Id });
            e.Property(x => x.Model).HasMaxLength(100);
            e.Property(x => x.PromptVersionHash).HasMaxLength(64);
            e.Property(x => x.CostUsd).HasPrecision(12, 6);
            e.HasIndex(x => new { x.ProjectId, x.TaskId });
        });

        m.Entity<ToolCall>(e =>
        {
            e.ToTable("tool_calls");
            e.HasKey(x => x.Id);
            e.HasOne<AgentRun>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.AgentRunId })
                .HasPrincipalKey(a => new { a.ProjectId, a.Id })
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Tool).HasMaxLength(60);
        });

        ChildOfTask<SandboxRun>(m, "sandbox_runs", e =>
        {
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.ProjectId, x.Id });
            e.Property(x => x.CommitSha).HasMaxLength(40);
            e.Property(x => x.ImageDigest).HasMaxLength(100);
            e.HasIndex(x => new { x.ProjectId, x.TaskId });
        });

        m.Entity<TestResultRow>(e =>
        {
            e.ToTable("test_results");
            e.HasKey(x => x.Id);
            e.HasOne<SandboxRun>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.SandboxRunId })
                .HasPrincipalKey(s => new { s.ProjectId, s.Id })
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Classification).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.ProjectId, x.SandboxRunId });
        });

        m.Entity<ReviewFindingRow>(e =>
        {
            e.ToTable("review_findings");
            e.HasKey(x => x.Id);
            e.HasOne<Artifact>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.ArtifactId })
                .HasPrincipalKey(a => new { a.ProjectId, a.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<AuditEvent>(e =>
        {
            e.ToTable("audit_events");
            e.HasKey(x => x.Id);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.ChainKey, x.Seq }).IsUnique();
            e.HasIndex(x => new { x.ProjectId, x.At });
            e.Property(x => x.ChainKey).HasMaxLength(40);
            e.Property(x => x.ActorType).HasMaxLength(20);
            e.Property(x => x.Action).HasMaxLength(100);
            e.Property(x => x.PrevHash).HasMaxLength(64);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.HasQueryFilter(x => x.ProjectId == CurrentAuditProjectId);
        });

        // ---- Layer 2: project query filters ----
        ProjectFilter<ProjectMember>(m);
        ProjectFilter<ProjectSettingsRow>(m);
        ProjectFilter<ProjectUsage>(m);
        ProjectFilter<RepositoryRow>(m);
        ProjectFilter<RepoSnapshot>(m);
        ProjectFilter<DevTask>(m);
        ProjectFilter<TaskTransition>(m);
        ProjectFilter<StepResult>(m);
        ProjectFilter<Artifact>(m);
        ProjectFilter<Approval>(m);
        ProjectFilter<AgentRun>(m);
        ProjectFilter<ToolCall>(m);
        ProjectFilter<SandboxRun>(m);
        ProjectFilter<TestResultRow>(m);
        ProjectFilter<ReviewFindingRow>(m);
    }

    /// <summary>Layer 2 and fail-safe for inserts: a new project-owned row must belong to the current project.</summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceProjectOnWrites();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceProjectOnWrites();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnforceProjectOnWrites()
    {
        foreach (var entry in ChangeTracker.Entries<IProjectOwned>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            if (entry.Entity.ProjectId != scope.Current)
                throw new ProjectScopeException(
                    $"{entry.Entity.GetType().Name} belongs to project {entry.Entity.ProjectId}, but the current project is {scope.Current}.");
        }
    }

    private void ProjectFilter<T>(ModelBuilder m) where T : class, IProjectOwned =>
        m.Entity<T>().HasQueryFilter(e => e.ProjectId == CurrentProjectId);

    private static void ChildOfTask<T>(ModelBuilder m, string table, Action<Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T>> configure)
        where T : class, IProjectOwned
    {
        m.Entity<T>(e =>
        {
            e.ToTable(table);
            configure(e);
        });
        // Composite key: a child row can only point at a task in the same project (layer 3).
        m.Entity<T>()
            .HasOne<DevTask>().WithMany()
            .HasForeignKey("ProjectId", "TaskId")
            .HasPrincipalKey(nameof(DevTask.ProjectId), nameof(DevTask.Id))
            .OnDelete(DeleteBehavior.Restrict);
    }

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

public sealed class ProjectIdConverter() : ValueConverter<ProjectId, Guid>(v => v.Value, v => new ProjectId(v));
