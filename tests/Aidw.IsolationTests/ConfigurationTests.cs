namespace Aidw.IsolationTests;

/// <summary>Database configuration: who the runtime role is and what protects each table.</summary>
[Collection(AidwCollection.Name)]
public sealed class ConfigurationTests(AidwFixture fx)
{
    [Fact]
    public async Task C1_runtime_role_cannot_bypass_row_level_security()
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection);
        var row = Assert.Single(await Sql.RowsAsync(conn,
            "SELECT current_user::text, rolsuper, rolbypassrls, rolcreaterole, rolcreatedb FROM pg_roles WHERE rolname = current_user"));
        Assert.Equal("aidw_app", row[0]);
        Assert.All(row.Skip(1), attribute => Assert.False((bool)attribute));
    }

    [Fact]
    public async Task C2_runtime_role_owns_nothing_in_the_schema()
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(conn, """
            SELECT (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                    WHERE n.nspname = 'aidw' AND pg_get_userbyid(c.relowner) = current_user)
                 + (SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                    WHERE n.nspname = 'aidw' AND pg_get_userbyid(p.proowner) = current_user)
                 + (SELECT count(*) FROM pg_namespace WHERE nspname = 'aidw' AND pg_get_userbyid(nspowner) = current_user)
            """));
    }

    [Theory]
    [InlineData("ALTER TABLE aidw.dev_tasks DISABLE ROW LEVEL SECURITY")]
    [InlineData("DROP POLICY project_select ON aidw.dev_tasks")]
    [InlineData("DROP TRIGGER audit_append_only ON aidw.audit_events")]
    [InlineData("TRUNCATE aidw.dev_tasks")]
    [InlineData("CREATE TABLE aidw.planted (id int)")]
    public async Task C3_runtime_role_cannot_change_the_schema(string statement)
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection, fx.A.Id);
        await Sql.AssertFailsAsync(conn, Sql.PermissionDenied, statement);
    }

    [Fact]
    public async Task C4_every_project_table_has_forced_row_level_security_and_policies()
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection);
        var tables = await Sql.RowsAsync(conn, """
            SELECT c.relname::text, c.relrowsecurity, c.relforcerowsecurity,
                   coalesce((SELECT string_agg(p.policyname::text, ',' ORDER BY p.policyname)
                             FROM pg_policies p WHERE p.schemaname = 'aidw' AND p.tablename = c.relname
                               AND p.policyname <> 'platform_read'), '')
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'ProjectId' AND NOT a.attisdropped
            WHERE n.nspname = 'aidw' AND c.relkind = 'r'
            """);

        // A new project table must be added to the fixture and to rls.sql.
        Assert.Equal(AidwFixture.ProjectTables.Order(), tables.Select(t => (string)t[0]).Order());
        foreach (var t in tables)
        {
            var name = (string)t[0];
            Assert.True((bool)t[1] && (bool)t[2], $"{name}: row-level security or FORCE is off");
            var expected = name switch
            {
                "audit_events" => "audit_insert,audit_select",
                "project_members" => "project_delete,project_insert,project_select,project_update",
                _ => "project_insert,project_select,project_update",
            };
            Assert.Equal(expected, (string)t[3]);
        }
    }

    [Fact]
    public async Task C5_the_old_scan_flag_and_policy_are_gone()
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection);
        Assert.True(await Sql.ScalarAsync<bool>(conn, "SELECT to_regprocedure('aidw.platform_scan()') IS NULL"));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(conn,
            "SELECT count(*) FROM pg_policies WHERE schemaname = 'aidw' AND (policyname = 'project_isolation' OR qual LIKE '%platform_scan%')"));
    }
}
