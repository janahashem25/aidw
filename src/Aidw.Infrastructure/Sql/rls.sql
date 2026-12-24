-- Project isolation layer 4: PostgreSQL row-level security. Applied by migration mode as aidw_owner.
-- Safe to run more than once.
--
-- One policy per command (M1): every read and write is limited to the current project.
-- The only cross-project read is platform_read, for the no-login role aidw_platform, used by the
-- SECURITY DEFINER scan functions in functions.sql. There is no session flag that widens access.
-- FORCE makes the policies apply to the table owner too.

CREATE OR REPLACE FUNCTION aidw.current_project() RETURNS uuid
LANGUAGE sql STABLE
SET search_path = pg_catalog, pg_temp
AS $$ SELECT nullif(current_setting('aidw.project_id', true), '')::uuid $$;

DO $$
DECLARE
    t text;
    project_tables text[] := ARRAY[
        'project_members', 'project_settings', 'project_usage',
        'repositories', 'repo_snapshots',
        'dev_tasks', 'task_transitions', 'step_results', 'artifacts', 'approvals',
        'agent_runs', 'tool_calls', 'sandbox_runs', 'test_results', 'review_findings'
    ];
    -- Tables read by the platform scan functions.
    platform_tables text[] := ARRAY['dev_tasks', 'project_settings', 'project_members'];
    -- The only project table the runtime role may delete from (member removal).
    delete_tables text[] := ARRAY['project_members'];
BEGIN
    FOREACH t IN ARRAY project_tables LOOP
        EXECUTE format('ALTER TABLE aidw.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE aidw.%I FORCE ROW LEVEL SECURITY', t);

        EXECUTE format('DROP POLICY IF EXISTS project_isolation ON aidw.%I', t);  -- pre-v2.1 policy
        EXECUTE format('DROP POLICY IF EXISTS project_select ON aidw.%I', t);
        EXECUTE format('DROP POLICY IF EXISTS project_insert ON aidw.%I', t);
        EXECUTE format('DROP POLICY IF EXISTS project_update ON aidw.%I', t);
        EXECUTE format('DROP POLICY IF EXISTS project_delete ON aidw.%I', t);
        EXECUTE format('DROP POLICY IF EXISTS platform_read ON aidw.%I', t);

        EXECUTE format('CREATE POLICY project_select ON aidw.%I FOR SELECT
                            USING ("ProjectId" = aidw.current_project())', t);
        EXECUTE format('CREATE POLICY project_insert ON aidw.%I FOR INSERT
                            WITH CHECK ("ProjectId" = aidw.current_project())', t);
        EXECUTE format('CREATE POLICY project_update ON aidw.%I FOR UPDATE
                            USING ("ProjectId" = aidw.current_project())
                            WITH CHECK ("ProjectId" = aidw.current_project())', t);

        IF t = ANY (delete_tables) THEN
            EXECUTE format('CREATE POLICY project_delete ON aidw.%I FOR DELETE
                                USING ("ProjectId" = aidw.current_project())', t);
        END IF;

        IF t = ANY (platform_tables) THEN
            EXECUTE format('CREATE POLICY platform_read ON aidw.%I FOR SELECT TO aidw_platform USING (true)', t);
        END IF;
    END LOOP;
END $$;

-- Audit: project chains are visible inside their project; the platform chain only outside any project.
-- No UPDATE or DELETE policy exists, so both are denied before the append-only trigger even runs.
ALTER TABLE aidw.audit_events ENABLE ROW LEVEL SECURITY;
ALTER TABLE aidw.audit_events FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS project_isolation ON aidw.audit_events;  -- pre-v2.1 policy
DROP POLICY IF EXISTS audit_select ON aidw.audit_events;
DROP POLICY IF EXISTS audit_insert ON aidw.audit_events;
CREATE POLICY audit_select ON aidw.audit_events FOR SELECT
    USING ("ProjectId" = aidw.current_project()
           OR ("ProjectId" IS NULL AND aidw.current_project() IS NULL));
CREATE POLICY audit_insert ON aidw.audit_events FOR INSERT
    WITH CHECK ("ProjectId" = aidw.current_project()
                OR ("ProjectId" IS NULL AND aidw.current_project() IS NULL));

CREATE OR REPLACE FUNCTION aidw.audit_append_only() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog, pg_temp
AS $$ BEGIN RAISE EXCEPTION 'audit_events is append-only'; END $$;

DROP TRIGGER IF EXISTS audit_append_only ON aidw.audit_events;
CREATE TRIGGER audit_append_only
    BEFORE UPDATE OR DELETE OR TRUNCATE ON aidw.audit_events
    FOR EACH STATEMENT EXECUTE FUNCTION aidw.audit_append_only();

-- The pre-v2.1 session flag is gone (H2). Policies that used it were dropped above.
DROP FUNCTION IF EXISTS aidw.platform_scan();
