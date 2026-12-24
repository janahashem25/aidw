-- Runtime privileges for aidw_app (H1). Applied by migration mode as aidw_owner, after functions.sql.
-- Starts from nothing every time, so a privilege removed here is really removed.
-- Default privileges are deliberately not used: a new table gets no access until it is added here,
-- and the startup security check refuses to start if a project table lacks row-level security.

REVOKE ALL ON ALL TABLES IN SCHEMA aidw FROM aidw_app;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA aidw FROM aidw_app;
REVOKE CREATE ON SCHEMA aidw FROM aidw_app;
GRANT USAGE ON SCHEMA aidw TO aidw_app;

-- Platform tables.
GRANT SELECT, INSERT, UPDATE ON aidw.users, aidw.projects TO aidw_app;

-- Project tables that change over time.
GRANT SELECT, INSERT, UPDATE ON
    aidw.project_settings, aidw.project_usage, aidw.dev_tasks, aidw.repo_snapshots
TO aidw_app;

-- The only table with DELETE (member removal).
GRANT SELECT, INSERT, UPDATE, DELETE ON aidw.project_members TO aidw_app;

-- Execution records and audit are insert-only.
GRANT SELECT, INSERT ON
    aidw.repositories,
    aidw.task_transitions, aidw.step_results, aidw.artifacts, aidw.approvals,
    aidw.agent_runs, aidw.tool_calls, aidw.sandbox_runs, aidw.test_results, aidw.review_findings,
    aidw.audit_events
TO aidw_app;

-- Identity columns.
GRANT USAGE ON ALL SEQUENCES IN SCHEMA aidw TO aidw_app;

-- The startup check reads which migrations are applied; the app never writes this table.
GRANT SELECT ON aidw.__ef_migrations TO aidw_app;

GRANT EXECUTE ON FUNCTION aidw.current_project() TO aidw_app;
