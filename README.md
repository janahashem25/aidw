# AI Developer Workspace (AIDW)

[![CI](https://github.com/janahashem25/aidw/actions/workflows/ci.yml/badge.svg)](https://github.com/janahashem25/aidw/actions/workflows/ci.yml)

A multi-project platform where AI agents plan, code, test and review a .NET change, and a person approves each important step.
.NET 10, PostgreSQL 17 (row-level security), Hangfire, SignalR, React and TypeScript.

**Current state:** Phase 1, plus keyword code search (a light version of Phase 2). The workflow, approvals, project isolation and audit log work end to end. The agents, builds, tests and pull requests are still simulated; the Planner can optionally use a local model.

![A list of tasks with the workflow progress of each one](docs/screenshots/tasks.png)

| Sign in | Task details |
| --- | --- |
| ![Sign-in screen](docs/screenshots/sign-in.png) | ![Workflow, results and history of one task](docs/screenshots/task-details.png) |

*Screenshots show sample data.*

## Web app

Needs Node.js 22 or newer. Start the Api and Worker first (see "First run"), then:

```powershell
cd web
npm.cmd install
npm.cmd run dev
```

Open http://localhost:5173 and sign in with the development login.

## Code search (light version of Phase 2)

![Code search results for the word approval, with file paths and line numbers](docs/screenshots/search.png)

*Sample project names; the results are from this repository's code.*

Search the words in a project's code: ranked files with line numbers, and how many tokens they would use as context for an agent.
It reads a local folder on the machine that runs the Api. Set one folder per project, by project key:

```powershell
dotnet user-secrets set "Search:Folders:orders-api" "C:\path\to\code" --project src/Aidw.Api
```

Restart the Api. To turn it off: `dotnet user-secrets remove "Search:Folders:orders-api" --project src/Aidw.Api`.

- The folder comes only from configuration, never from a request, and two projects cannot share or nest folders.
- Links are not followed. `.env`, key, certificate, `appsettings*` and secret files are skipped, and secret-looking values are masked.
  Masking is a safety net, not a secret scanner.
- Nothing is stored in the database or sent anywhere. There is no database change.
- Not done compared with the Phase 2 specification: snapshots at a commit, sandboxed indexing, symbol graph, embeddings and vector search.

## Planner with a local model (Ollama)

![A finished task showing the plan written by the local model: steps, files, risks and testing](docs/screenshots/plan.png)

*Sample project names; the plan text is what qwen2.5-coder:3b wrote on a CPU. It is not fully right (some of the listed changes are not needed), which is why a person reviews it.*

![A finished task showing the code changes the local model proposed, as a diff for two files](docs/screenshots/diff.png)

*Sample project names; the diff is what qwen2.5-coder:3b proposed for this request. It still needs fixing: the new C# line is badly indented, and the web type gets a `Description` field with a capital D (off the right edge) that the Api does not send. Nothing was applied.*

By default every agent is simulated. The Planner and the Coder can use a model that runs on your own machine, so no key is needed and no code leaves it. The Coder proposes changes to up to three files of the approved plan; you read the diffs and approve or reject them. Your files are never changed.

```powershell
ollama pull qwen2.5-coder:3b
dotnet user-secrets set "Ai:Provider" "Ollama" --project src/Aidw.Worker
dotnet user-secrets set "Search:Folders:orders-api" "C:\path\to\code" --project src/Aidw.Worker
```

Restart the Worker and create a task. To go back: `dotnet user-secrets remove "Ai:Provider" --project src/Aidw.Worker`.

- The Planner sends the model a few code excerpts and the lines that mention the request's words. Write the request in English.
- Without a GPU one plan takes a few minutes. A small model makes mistakes, which is why a person approves the plan.
- Only a loopback address is accepted for `Ai:Ollama:Url`. Coding, testing and review are still simulated.

## Evaluation

`tools/Aidw.Eval` runs eight fixed tasks on this repository through the Planner and the Coder with the local model. It
counts how often the Planner lists the right file, how often the Coder produces a valid diff and whether the new lines
contain the expected text. It does not check that the code compiles or is correct. It uses no database and changes no
source file. With Ollama running and no GPU, expect it to take about half an hour or more.

```powershell
dotnet run --project tools/Aidw.Eval                          # all tasks, writes docs/evaluation.md
dotnet run --project tools/Aidw.Eval -- project-description   # one task, prints the diff
```

## Retrying a failed task

When planning or coding fails, a project Owner can press **Retry** on the same task. It uses up a coding attempt or a replan,
and the Coder is told why its last answer could not be used. Tasks stopped by policy, budget or time cannot be retried.

## Narrowing a plan

A small model often lists files that do not need to change. When a request names a type that the code declares, the plan
keeps the files that declare it and any new files, and lists what it left out under risks. The evaluation reports the
model's own answer and the narrowed one side by side.

## Status

Phase 1 (Foundation) is built. Phase 2 has a light version: keyword search over a local folder. With a local model, the
Planner writes the plan and the Coder proposes changes as diffs for your approval. The diffs are never applied, built or run.
Testing, review and publishing are **simulated**. A first evaluation of the Planner and the Coder runs from the command line
(see below). Not built yet: commit snapshots, the sandbox, the symbol graph, vector search and the full benchmark.

| Project | What it does |
| --- | --- |
| `src/Aidw.Domain` | State machine, Policy Engine with project scope, patch validator, contracts, budgets, audit chain, admission scheduler, code search and plan parsing. No dependencies. |
| `src/Aidw.Infrastructure` | EF Core + PostgreSQL with four-layer project isolation, transition service, audit writer, leases, idempotent steps, model gateway (budgets, concurrency, usage), Hangfire jobs, Ollama client and Planner, simulated step handlers |
| `src/Aidw.Api` | Minimal APIs under `/api/projects/{projectId}`, GitHub sign-in (plus a Development-only dev login), approvals, code search, SignalR hub `/hubs/tasks`, OpenAPI at `/openapi/v1.json` |
| `src/Aidw.Worker` | Hangfire server: step jobs, admission (round-robin across projects) and recovery (expired leases and approvals) every minute |
| `tests/Aidw.Domain.Tests` | 129 xUnit test cases |
| `tests/Aidw.IsolationTests` | 41 tests that try to cross from one project into another |
| `tools/Aidw.Eval` | Runs fixed tasks through the Planner and the Coder and reports the results |
| `web` | React app: projects, code search, tasks, approvals, results and history |

## Requirements

- .NET 10 SDK
- Node.js 22 or newer (web app)
- Ollama (optional, for the local Planner)
- PostgreSQL 16 or 17 (local install or `docker compose up -d`)
- EF Core tools: `dotnet tool install --global dotnet-ef`

## Database roles (security remediation, v2.1)

| Role | Used for | Can |
| --- | --- | --- |
| `aidw_owner` | Migration mode only (`--migrate`) | Own the `aidw` schema; run migrations, `rls.sql`, `functions.sql`, `grants.sql` |
| `aidw_app` | Api and Worker at runtime | Read and write rows under row-level security; never alter tables, policies or triggers |
| `aidw_platform` | Nobody logs in; owns the platform scan functions | Read a few ID and state columns, only through those functions |

Databases: `aidw_sec` (development) and `aidw_sec_test` (isolation tests). The old `aidw` database is never used or changed.

## First run

**1. Bootstrap the roles and databases (once, as the PostgreSQL superuser):**

```powershell
$env:PGPASSWORD = "postgres"
& "C:\Program Files\PostgreSQL\17\bin\psql.exe" -U postgres -h localhost -v owner_password=aidw_owner_dev -v app_password=aidw_app_dev -f scripts\db\bootstrap.sql
```

**2. Store the connection strings in user secrets (passwords never go in appsettings.json):**

```powershell
dotnet user-secrets set "ConnectionStrings:AidwOwner" "Host=localhost;Port=5432;Database=aidw_sec;Username=aidw_owner;Password=aidw_owner_dev" --project src/Aidw.Api
dotnet user-secrets set "ConnectionStrings:Aidw" "Host=localhost;Port=5432;Database=aidw_sec;Username=aidw_app;Password=aidw_app_dev" --project src/Aidw.Api
dotnet user-secrets set "ConnectionStrings:Aidw" "Host=localhost;Port=5432;Database=aidw_sec;Username=aidw_app;Password=aidw_app_dev" --project src/Aidw.Worker
```

**3. Migration mode (as `aidw_owner`; run again after pulling new migrations):**

```powershell
dotnet run --project src/Aidw.Api -- --migrate
```

**4. Start the Api and Worker (as `aidw_app`), then run the demo:**

```powershell
$env:AIDW_ENABLE_DEV_LOGIN = "1"; dotnet run --project src/Aidw.Api      # window 1
dotnet run --project src/Aidw.Worker                                     # window 2
powershell -ExecutionPolicy Bypass -File scripts\demo.ps1                # window 3
```

Both processes run a read-only **security startup check** and refuse to start if, for example, they connect as a
superuser or schema owner, a project table lacks row-level security, or migrations are pending.

**Connection limits.** Each process caps its three pools (`Database:AppPoolSize`, `PlatformPoolSize`, `JobPoolSize` in
`appsettings.json`). One Api and one Worker use at most 85 connections, under PostgreSQL's default `max_connections` of 100.
Before running more instances, lower the caps or raise `max_connections`.

## Creating a migration

```powershell
$env:ConnectionStrings__AidwOwner = "Host=localhost;Port=5432;Database=aidw_sec;Username=aidw_owner;Password=aidw_owner_dev"
dotnet ef migrations add <Name> --project src/Aidw.Infrastructure --startup-project src/Aidw.Infrastructure --output-dir Persistence/Migrations
dotnet run --project src/Aidw.Api -- --migrate
```

A new project-owned table must also be added to `Sql/rls.sql` and `Sql/grants.sql`; the startup check refuses to start until it is.

## Rollback

| Change | Rollback |
| --- | --- |
| Roles and databases (bootstrap) | `DROP DATABASE aidw_sec; DROP DATABASE aidw_sec_test; DROP ROLE aidw_app, aidw_platform, aidw_owner;` (as `postgres`) |
| Code (any batch) | Revert the commit, or restore the previous zip |
| Back to the old database | Set `ConnectionStrings:Aidw` to `Host=localhost;Port=5432;Database=aidw;Username=aidw;Password=aidw` for the Api and Worker, with the previous code |
| Startup check blocks a start | Temporarily set `Security:StartupCheck` to `Warn` (logs problems) or `Off`; fix, then return to `Enforce` |

## Troubleshooting

- **`permission denied for database aidw_sec` when the Worker or Api starts Hangfire:** run as `postgres`
  `GRANT CREATE ON DATABASE aidw_sec TO aidw_app;` (Hangfire setup only; row-level security is unaffected).
- **`Security startup check failed`:** the log lists each problem and the fix, usually "Run migration mode".
- **Dev login returns 404:** set `$env:AIDW_ENABLE_DEV_LOGIN = "1"` in the Api window before `dotnet run`.

## Isolation tests

41 test cases that try to cross from one project into another: database configuration, reads, writes, platform scan
functions, connection pools, SignalR, jobs, dev login and the full workflow.

They run **only** against `aidw_sec_test`, and **drop and rebuild its `aidw` schema** on every run.

```powershell
$env:AIDW_TEST_OWNER_CONNECTION = "Host=localhost;Port=5432;Database=aidw_sec_test;Username=aidw_owner;Password=aidw_owner_dev"
$env:AIDW_TEST_APP_CONNECTION = "Host=localhost;Port=5432;Database=aidw_sec_test;Username=aidw_app;Password=aidw_app_dev"
dotnet test tests/Aidw.IsolationTests
```

`dotnet test` with no project path runs the unit tests and the isolation tests, so it needs the two variables too.
The EF Core migration must exist first (see "Creating a migration").

## Sign-in

- **Development:** `POST /auth/dev-login` with `{ "login": "dev" }` signs in as a platform Admin. It needs the Development
  environment, `Auth:EnableDevLogin`, and `AIDW_ENABLE_DEV_LOGIN=1`; never set that variable on a shared or test server.
- **GitHub:** set `Auth:GitHub:ClientId` and `Auth:GitHub:ClientSecret` (user secrets), callback `/auth/github/callback`.
  Only logins in `Auth:AdminGitHubLogins` or `Auth:AllowedGitHubLogins` can sign in.

## Project isolation

Every project-owned table has a `ProjectId`. Four layers keep projects apart:

1. Routes under `/api/projects/{projectId}`; non-members get 404 (`ProjectAccessFilter`).
2. EF Core query filters on the current `IProjectScope`; a query without a scope throws.
3. Composite foreign keys `(ProjectId, ParentId)`, so a row cannot point at another project's row.
4. PostgreSQL row-level security (`src/Aidw.Infrastructure/Sql/rls.sql`): one policy per command, forced for every role;
   the runtime role owns nothing, and cross-project reads exist only as six `SECURITY DEFINER` functions (`Sql/functions.sql`).

Background jobs carry `(projectId, taskId)` and load the task under that project's scope; a mismatch stops the job before any side effect.
