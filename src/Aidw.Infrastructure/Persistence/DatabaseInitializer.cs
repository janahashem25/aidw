using Aidw.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Aidw.Infrastructure.Persistence;

public enum StartupCheckMode
{
    /// <summary>Refuse to start when any check fails (default).</summary>
    Enforce,
    /// <summary>Log failures and start anyway. Rollback switch only.</summary>
    Warn,
    /// <summary>Skip the checks. Rollback switch only.</summary>
    Off,
}

/// <summary>
/// Database setup in two strictly separate modes:
/// <list type="bullet">
/// <item><see cref="MigrateAsync"/> runs as the owner role, only in migration mode (`--migrate`): EF migrations, then rls.sql, functions.sql, grants.sql.</item>
/// <item><see cref="VerifyAsync"/> runs as the runtime role at every normal start: read-only checks; never changes anything.</item>
/// </list>
/// </summary>
public static class DatabaseInitializer
{
    private static readonly string[] Scripts = ["rls.sql", "functions.sql", "grants.sql"];

    /// <summary>Applies migrations and the security scripts with the owner connection. Never used by a normal start.</summary>
    public static async Task MigrateAsync(string ownerConnectionString, ILogger log, CancellationToken ct = default)
    {
        await using var dataSource = PlatformDataSources.Build(ownerConnectionString, "aidw-migrate");

        await using (var check = await dataSource.OpenConnectionAsync(ct))
        await using (var cmd = new NpgsqlCommand("SELECT current_user, rolsuper FROM pg_roles WHERE rolname = current_user", check))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            await reader.ReadAsync(ct);
            log.LogInformation("Migration mode connected as {Role}.", reader.GetString(0));
            if (reader.GetBoolean(1))
                log.LogWarning("Migration mode is running as a superuser. Use the aidw_owner role created by scripts/db/bootstrap.sql.");
        }

        var options = new DbContextOptionsBuilder<AidwDbContext>()
            .UseNpgsql(dataSource, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations", AidwDbContext.Schema))
            .Options;
        await using (var db = new AidwDbContext(options, new ProjectScope()))
        {
            var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
            if (pending.Count == 0 && !(await db.Database.GetAppliedMigrationsAsync(ct)).Any())
                throw new InvalidOperationException(
                    "No EF Core migrations found. Create the first one with: " +
                    "dotnet ef migrations add Initial --project src/Aidw.Infrastructure --startup-project src/Aidw.Infrastructure --output-dir Persistence/Migrations");
            if (pending.Count > 0)
            {
                log.LogInformation("Applying {Count} migration(s): {Names}", pending.Count, string.Join(", ", pending));
                await db.Database.MigrateAsync(ct);
            }
            else
            {
                log.LogInformation("Schema is up to date.");
            }
        }

        foreach (var script in Scripts)
        {
            var sql = await ReadEmbeddedAsync($"Aidw.Infrastructure.Sql.{script}");
            await using var conn = await dataSource.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await using (var cmd = new NpgsqlCommand(sql, conn, tx))
                await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            log.LogInformation("Applied {Script}.", script);
        }
    }

    /// <summary>
    /// Read-only security checks with the runtime connection. Throws in Enforce mode when any check fails.
    /// </summary>
    public static async Task VerifyAsync(IServiceProvider services, IConfiguration config, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("SecurityCheck");
        var mode = config.GetValue("Security:StartupCheck", StartupCheckMode.Enforce);
        if (mode == StartupCheckMode.Off)
        {
            log.LogWarning("Security startup check is OFF (Security:StartupCheck = Off). Use this only to roll back.");
            return;
        }

        var problems = new List<string>();
        var dataSource = scope.ServiceProvider.GetRequiredService<NpgsqlDataSource>();
        await using (var conn = await dataSource.OpenConnectionAsync(ct))
        {
            // 1. The runtime role must not be able to bypass row-level security.
            var role = await ScalarRowAsync(conn,
                "SELECT current_user::text, rolsuper, rolbypassrls FROM pg_roles WHERE rolname = current_user", ct);
            var roleName = (string)role[0];
            if ((bool)role[1]) problems.Add($"Runtime role '{roleName}' is a superuser; superusers bypass row-level security.");
            if ((bool)role[2]) problems.Add($"Runtime role '{roleName}' has BYPASSRLS.");

            // 2. The runtime role must own nothing in the schema (an owner can disable policies).
            var owned = (long)(await ScalarAsync(conn, """
                SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = 'aidw' AND pg_get_userbyid(c.relowner) = current_user
                """, ct))!;
            var ownsSchema = (bool)(await ScalarAsync(conn,
                "SELECT coalesce((SELECT pg_get_userbyid(nspowner) = current_user FROM pg_namespace WHERE nspname = 'aidw'), false)", ct))!;
            if (owned > 0 || ownsSchema)
                problems.Add($"Runtime role '{roleName}' owns the aidw schema or {owned} object(s) in it. Connect as aidw_app and migrate as aidw_owner.");

            // 3. Every table with a ProjectId has row-level security, FORCE, and its policies.
            var unprotected = await ListAsync(conn, """
                SELECT c.relname::text FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'ProjectId' AND NOT a.attisdropped
                WHERE n.nspname = 'aidw' AND c.relkind = 'r'
                  AND (NOT c.relrowsecurity OR NOT c.relforcerowsecurity
                       OR (c.relname <> 'audit_events' AND (
                           SELECT count(*) FROM pg_policies p
                           WHERE p.schemaname = 'aidw' AND p.tablename = c.relname
                             AND p.policyname IN ('project_select', 'project_insert', 'project_update')) < 3)
                       OR (c.relname = 'audit_events' AND (
                           SELECT count(*) FROM pg_policies p
                           WHERE p.schemaname = 'aidw' AND p.tablename = c.relname
                             AND p.policyname IN ('audit_select', 'audit_insert')) < 2))
                ORDER BY 1
                """, ct);
            if (unprotected.Count > 0)
                problems.Add($"Tables without full row-level security: {string.Join(", ", unprotected)}. Run migration mode.");

            // 4. The old session flag and its policy must be gone.
            var legacy = (bool)(await ScalarAsync(conn, """
                SELECT to_regprocedure('aidw.platform_scan()') IS NOT NULL
                    OR EXISTS (SELECT 1 FROM pg_policies WHERE schemaname = 'aidw' AND policyname = 'project_isolation')
                """, ct))!;
            if (legacy) problems.Add("The pre-v2.1 platform_scan flag or project_isolation policy still exists. Run migration mode.");

            // 5. The runtime role can call the scan functions but cannot become their owner.
            var functions = await ListAsync(conn, """
                SELECT f FROM unnest(ARRAY[
                    'aidw.recover_candidates(timestamptz,integer)', 'aidw.expired_approvals(timestamptz,integer)',
                    'aidw.queued_tasks(integer)', 'aidw.active_counts()', 'aidw.project_max_active()', 'aidw.memberships(uuid)']) AS f
                WHERE CASE WHEN to_regprocedure(f) IS NULL THEN true
                           ELSE NOT has_function_privilege(to_regprocedure(f)::oid, 'EXECUTE') END
                """, ct);
            if (functions.Count > 0) problems.Add($"Missing scan functions or EXECUTE rights: {string.Join(", ", functions)}. Run migration mode.");
            var platformMember = (bool)(await ScalarAsync(conn,
                "SELECT CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'aidw_platform') THEN pg_has_role(current_user, 'aidw_platform', 'MEMBER') ELSE false END", ct))!;
            if (platformMember) problems.Add($"Runtime role '{roleName}' is a member of aidw_platform.");
        }

        // 6. All migrations are applied (the runtime role can read the history table, nothing else).
        var db = scope.ServiceProvider.GetRequiredService<AidwDbContext>();
        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        if (pending.Count > 0)
            problems.Add($"Pending migrations: {string.Join(", ", pending)}. Run: dotnet run --project src/Aidw.Api -- --migrate");

        if (problems.Count == 0)
        {
            log.LogInformation("Security startup check passed.");
            return;
        }

        foreach (var p in problems) log.LogError("Security check failed: {Problem}", p);
        if (mode == StartupCheckMode.Enforce)
            throw new InvalidOperationException(
                $"Security startup check failed ({problems.Count} problem(s)); see the log. " +
                "Set Security:StartupCheck to Warn only to roll back temporarily.");
        log.LogWarning("Starting anyway because Security:StartupCheck = Warn.");
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        return await cmd.ExecuteScalarAsync(ct);
    }

    private static async Task<object[]> ScalarRowAsync(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("Query returned no row: " + sql);
        var values = new object[reader.FieldCount];
        reader.GetValues(values);
        return values;
    }

    private static async Task<List<string>> ListAsync(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<string>();
        while (await reader.ReadAsync(ct)) list.Add(reader.GetString(0));
        return list;
    }

    private static async Task<string> ReadEmbeddedAsync(string name)
    {
        var asm = typeof(DatabaseInitializer).Assembly;
        await using var stream = asm.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource {name} not found.");
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
