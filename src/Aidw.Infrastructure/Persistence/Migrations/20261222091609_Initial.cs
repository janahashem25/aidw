using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Aidw.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "aidw");

            migrationBuilder.CreateTable(
                name: "projects",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_projects", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "users",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GitHubUserId = table.Column<long>(type: "bigint", nullable: false),
                    Login = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PlatformRole = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IsAllowed = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_users", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "audit_events",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    ChainKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Seq = table.Column<long>(type: "bigint", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    ActorType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ActorId = table.Column<string>(type: "text", nullable: true),
                    Action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Target = table.Column<string>(type: "text", nullable: true),
                    Decision = table.Column<string>(type: "text", nullable: true),
                    PolicyRule = table.Column<string>(type: "text", nullable: true),
                    Detail = table.Column<string>(type: "text", nullable: true),
                    PrevHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_audit_events_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "aidw",
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "project_settings",
                schema: "aidw",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Settings = table.Column<string>(type: "jsonb", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_settings", x => x.ProjectId);
                    table.ForeignKey(
                        name: "FK_project_settings_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "aidw",
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "project_usage",
                schema: "aidw",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    TokensIn = table.Column<long>(type: "bigint", nullable: false),
                    TokensOut = table.Column<long>(type: "bigint", nullable: false),
                    CostUsd = table.Column<decimal>(type: "numeric(14,6)", precision: 14, scale: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_usage", x => new { x.ProjectId, x.Month });
                    table.ForeignKey(
                        name: "FK_project_usage_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "aidw",
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "repositories",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    InstallationId = table.Column<long>(type: "bigint", nullable: false),
                    GitHubRepositoryId = table.Column<long>(type: "bigint", nullable: false),
                    Owner = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DefaultBranch = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    IsBenchmarkFixture = table.Column<bool>(type: "boolean", nullable: false),
                    ConnectedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repositories", x => x.Id);
                    table.UniqueConstraint("AK_repositories_ProjectId_Id", x => new { x.ProjectId, x.Id });
                    table.ForeignKey(
                        name: "FK_repositories_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "aidw",
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "project_members",
                schema: "aidw",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AddedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    AddedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_members", x => new { x.ProjectId, x.UserId });
                    table.ForeignKey(
                        name: "FK_project_members_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "aidw",
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_project_members_users_UserId",
                        column: x => x.UserId,
                        principalSchema: "aidw",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "dev_tasks",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    RepositoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    BaseSnapshotId = table.Column<Guid>(type: "uuid", nullable: true),
                    BaseSha = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Request = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    EndReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    Replans = table.Column<int>(type: "integer", nullable: false),
                    CriticalFixUsed = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    LeaseOwner = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LeaseExpiresAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    CancelRequested = table.Column<bool>(type: "boolean", nullable: false),
                    TokenBudget = table.Column<long>(type: "bigint", nullable: false),
                    CostBudgetUsd = table.Column<decimal>(type: "numeric(10,4)", precision: 10, scale: 4, nullable: false),
                    TokensUsed = table.Column<long>(type: "bigint", nullable: false),
                    CostUsedUsd = table.Column<decimal>(type: "numeric(10,4)", precision: 10, scale: 4, nullable: false),
                    ActiveSeconds = table.Column<int>(type: "integer", nullable: false),
                    Branch = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PrNumber = table.Column<int>(type: "integer", nullable: true),
                    FinalCommitSha = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreateIdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    StateEnteredAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_tasks", x => x.Id);
                    table.UniqueConstraint("AK_dev_tasks_ProjectId_Id", x => new { x.ProjectId, x.Id });
                    table.ForeignKey(
                        name: "FK_dev_tasks_repositories_ProjectId_RepositoryId",
                        columns: x => new { x.ProjectId, x.RepositoryId },
                        principalSchema: "aidw",
                        principalTable: "repositories",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "repo_snapshots",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    RepositoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    CommitSha = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IndexedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repo_snapshots", x => x.Id);
                    table.UniqueConstraint("AK_repo_snapshots_ProjectId_Id", x => new { x.ProjectId, x.Id });
                    table.ForeignKey(
                        name: "FK_repo_snapshots_repositories_ProjectId_RepositoryId",
                        columns: x => new { x.ProjectId, x.RepositoryId },
                        principalSchema: "aidw",
                        principalTable: "repositories",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "agent_runs",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    TaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    Agent = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    Model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PromptVersionHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OutputArtifactId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TokensIn = table.Column<long>(type: "bigint", nullable: false),
                    TokensOut = table.Column<long>(type: "bigint", nullable: false),
                    CostUsd = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_runs", x => x.Id);
                    table.UniqueConstraint("AK_agent_runs_ProjectId_Id", x => new { x.ProjectId, x.Id });
                    table.ForeignKey(
                        name: "FK_agent_runs_dev_tasks_ProjectId_TaskId",
                        columns: x => new { x.ProjectId, x.TaskId },
                        principalSchema: "aidw",
                        principalTable: "dev_tasks",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "artifacts",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    TaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_artifacts", x => x.Id);
                    table.UniqueConstraint("AK_artifacts_ProjectId_Id", x => new { x.ProjectId, x.Id });
                    table.ForeignKey(
                        name: "FK_artifacts_dev_tasks_ProjectId_TaskId",
                        columns: x => new { x.ProjectId, x.TaskId },
                        principalSchema: "aidw",
                        principalTable: "dev_tasks",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "sandbox_runs",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    TaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    CommitSha = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ImageDigest = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Command = table.Column<string>(type: "text", nullable: false),
                    BuildSucceeded = table.Column<bool>(type: "boolean", nullable: false),
                    ExitCode = table.Column<int>(type: "integer", nullable: false),
                    TimedOut = table.Column<bool>(type: "boolean", nullable: false),
                    DurationMs = table.Column<long>(type: "bigint", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sandbox_runs", x => x.Id);
                    table.UniqueConstraint("AK_sandbox_runs_ProjectId_Id", x => new { x.ProjectId, x.Id });
                    table.ForeignKey(
                        name: "FK_sandbox_runs_dev_tasks_ProjectId_TaskId",
                        columns: x => new { x.ProjectId, x.TaskId },
                        principalSchema: "aidw",
                        principalTable: "dev_tasks",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "step_results",
                schema: "aidw",
                columns: table => new
                {
                    IdempotencyKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    TaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ResultTrigger = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ResultJson = table.Column<string>(type: "jsonb", nullable: true),
                    At = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_step_results", x => x.IdempotencyKey);
                    table.ForeignKey(
                        name: "FK_step_results_dev_tasks_ProjectId_TaskId",
                        columns: x => new { x.ProjectId, x.TaskId },
                        principalSchema: "aidw",
                        principalTable: "dev_tasks",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "task_transitions",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    TaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromState = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ToState = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Actor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EndReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_transitions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_task_transitions_dev_tasks_ProjectId_TaskId",
                        columns: x => new { x.ProjectId, x.TaskId },
                        principalSchema: "aidw",
                        principalTable: "dev_tasks",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tool_calls",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Tool = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Arguments = table.Column<string>(type: "text", nullable: false),
                    ResultSummary = table.Column<string>(type: "text", nullable: false),
                    PolicyDecision = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_calls", x => x.Id);
                    table.ForeignKey(
                        name: "FK_tool_calls_agent_runs_ProjectId_AgentRunId",
                        columns: x => new { x.ProjectId, x.AgentRunId },
                        principalSchema: "aidw",
                        principalTable: "agent_runs",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "approvals",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    TaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArtifactId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArtifactHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Gate = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Decision = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Comment = table.Column<string>(type: "text", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_approvals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_approvals_artifacts_ProjectId_ArtifactId",
                        columns: x => new { x.ProjectId, x.ArtifactId },
                        principalSchema: "aidw",
                        principalTable: "artifacts",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_approvals_dev_tasks_ProjectId_TaskId",
                        columns: x => new { x.ProjectId, x.TaskId },
                        principalSchema: "aidw",
                        principalTable: "dev_tasks",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_approvals_users_UserId",
                        column: x => x.UserId,
                        principalSchema: "aidw",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "review_findings",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArtifactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Severity = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FilePath = table.Column<string>(type: "text", nullable: false),
                    Line = table.Column<int>(type: "integer", nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_review_findings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_review_findings_artifacts_ProjectId_ArtifactId",
                        columns: x => new { x.ProjectId, x.ArtifactId },
                        principalSchema: "aidw",
                        principalTable: "artifacts",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "test_results",
                schema: "aidw",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    SandboxRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    TestName = table.Column<string>(type: "text", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Classification = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Hidden = table.Column<bool>(type: "boolean", nullable: false),
                    DurationMs = table.Column<long>(type: "bigint", nullable: false),
                    Message = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_results", x => x.Id);
                    table.ForeignKey(
                        name: "FK_test_results_sandbox_runs_ProjectId_SandboxRunId",
                        columns: x => new { x.ProjectId, x.SandboxRunId },
                        principalSchema: "aidw",
                        principalTable: "sandbox_runs",
                        principalColumns: new[] { "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_agent_runs_ProjectId_TaskId",
                schema: "aidw",
                table: "agent_runs",
                columns: new[] { "ProjectId", "TaskId" });

            migrationBuilder.CreateIndex(
                name: "IX_approvals_ProjectId_ArtifactId",
                schema: "aidw",
                table: "approvals",
                columns: new[] { "ProjectId", "ArtifactId" });

            migrationBuilder.CreateIndex(
                name: "IX_approvals_ProjectId_IdempotencyKey",
                schema: "aidw",
                table: "approvals",
                columns: new[] { "ProjectId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_approvals_ProjectId_TaskId",
                schema: "aidw",
                table: "approvals",
                columns: new[] { "ProjectId", "TaskId" });

            migrationBuilder.CreateIndex(
                name: "IX_approvals_UserId",
                schema: "aidw",
                table: "approvals",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_artifacts_ProjectId_TaskId_Kind_Attempt",
                schema: "aidw",
                table: "artifacts",
                columns: new[] { "ProjectId", "TaskId", "Kind", "Attempt" });

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_ChainKey_Seq",
                schema: "aidw",
                table: "audit_events",
                columns: new[] { "ChainKey", "Seq" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_ProjectId_At",
                schema: "aidw",
                table: "audit_events",
                columns: new[] { "ProjectId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_dev_tasks_ProjectId_CreateIdempotencyKey",
                schema: "aidw",
                table: "dev_tasks",
                columns: new[] { "ProjectId", "CreateIdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_dev_tasks_ProjectId_RepositoryId",
                schema: "aidw",
                table: "dev_tasks",
                columns: new[] { "ProjectId", "RepositoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_dev_tasks_ProjectId_State",
                schema: "aidw",
                table: "dev_tasks",
                columns: new[] { "ProjectId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_dev_tasks_State_LeaseExpiresAt",
                schema: "aidw",
                table: "dev_tasks",
                columns: new[] { "State", "LeaseExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_dev_tasks_State_StateEnteredAt",
                schema: "aidw",
                table: "dev_tasks",
                columns: new[] { "State", "StateEnteredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_project_members_UserId",
                schema: "aidw",
                table: "project_members",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_projects_Key",
                schema: "aidw",
                table: "projects",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_repo_snapshots_ProjectId_RepositoryId_CommitSha",
                schema: "aidw",
                table: "repo_snapshots",
                columns: new[] { "ProjectId", "RepositoryId", "CommitSha" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_repositories_GitHubRepositoryId",
                schema: "aidw",
                table: "repositories",
                column: "GitHubRepositoryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_repositories_ProjectId",
                schema: "aidw",
                table: "repositories",
                column: "ProjectId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_review_findings_ProjectId_ArtifactId",
                schema: "aidw",
                table: "review_findings",
                columns: new[] { "ProjectId", "ArtifactId" });

            migrationBuilder.CreateIndex(
                name: "IX_sandbox_runs_ProjectId_TaskId",
                schema: "aidw",
                table: "sandbox_runs",
                columns: new[] { "ProjectId", "TaskId" });

            migrationBuilder.CreateIndex(
                name: "IX_step_results_ProjectId_TaskId",
                schema: "aidw",
                table: "step_results",
                columns: new[] { "ProjectId", "TaskId" });

            migrationBuilder.CreateIndex(
                name: "IX_task_transitions_ProjectId_TaskId_At",
                schema: "aidw",
                table: "task_transitions",
                columns: new[] { "ProjectId", "TaskId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_test_results_ProjectId_SandboxRunId",
                schema: "aidw",
                table: "test_results",
                columns: new[] { "ProjectId", "SandboxRunId" });

            migrationBuilder.CreateIndex(
                name: "IX_tool_calls_ProjectId_AgentRunId",
                schema: "aidw",
                table: "tool_calls",
                columns: new[] { "ProjectId", "AgentRunId" });

            migrationBuilder.CreateIndex(
                name: "IX_users_GitHubUserId",
                schema: "aidw",
                table: "users",
                column: "GitHubUserId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "approvals",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "audit_events",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "project_members",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "project_settings",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "project_usage",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "repo_snapshots",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "review_findings",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "step_results",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "task_transitions",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "test_results",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "tool_calls",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "users",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "artifacts",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "sandbox_runs",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "agent_runs",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "dev_tasks",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "repositories",
                schema: "aidw");

            migrationBuilder.DropTable(
                name: "projects",
                schema: "aidw");
        }
    }
}
