-- Platform scan functions (H2). Applied by migration mode as aidw_owner, after rls.sql.
-- These are the ONLY cross-project reads available to the runtime role aidw_app.
--
-- Every function:
--   * is SECURITY DEFINER and owned by aidw_platform (no login, no BYPASSRLS);
--   * has a fixed search_path and names every table as aidw.<table>;
--   * returns IDs, states and counts only, never project content;
--   * clamps its row limit to 500;
--   * is executable by aidw_app only.
-- aidw_platform can read only the columns granted below, and only through the platform_read policies.
--
-- The state lists below must match TaskStates in Aidw.Domain (checked by the isolation tests).

-- ---- Column-level read access for the function owner ----
REVOKE ALL ON ALL TABLES IN SCHEMA aidw FROM aidw_platform;
GRANT USAGE ON SCHEMA aidw TO aidw_platform;
GRANT SELECT ("ProjectId", "Id", "State", "LeaseExpiresAt", "UpdatedAt", "StateEnteredAt") ON aidw.dev_tasks TO aidw_platform;
GRANT SELECT ("ProjectId", "Settings") ON aidw.project_settings TO aidw_platform;
GRANT SELECT ("ProjectId", "UserId", "Role") ON aidw.project_members TO aidw_platform;
GRANT SELECT ("Id", "Key", "Name", "Status") ON aidw.projects TO aidw_platform;

-- ALTER FUNCTION ... OWNER TO requires the new owner to have CREATE on the schema; grant it only for this script.
GRANT CREATE ON SCHEMA aidw TO aidw_platform;

CREATE OR REPLACE FUNCTION aidw.recover_candidates(p_now timestamptz, p_limit integer DEFAULT 200)
RETURNS TABLE (project_id uuid, task_id uuid)
LANGUAGE sql STABLE SECURITY DEFINER
SET search_path = pg_catalog, pg_temp
AS $$
    SELECT t."ProjectId", t."Id"
    FROM aidw.dev_tasks t
    WHERE t."State" IN ('PreparingBaseline', 'Planning', 'Coding', 'Testing', 'Reviewing', 'Publishing')
      AND (t."LeaseExpiresAt" IS NULL OR t."LeaseExpiresAt" < p_now)
    ORDER BY t."UpdatedAt"
    LIMIT least(greatest(coalesce(p_limit, 200), 1), 500)
$$;

CREATE OR REPLACE FUNCTION aidw.expired_approvals(p_now timestamptz, p_limit integer DEFAULT 200)
RETURNS TABLE (project_id uuid, task_id uuid)
LANGUAGE sql STABLE SECURITY DEFINER
SET search_path = pg_catalog, pg_temp
AS $$
    SELECT t."ProjectId", t."Id"
    FROM aidw.dev_tasks t
    JOIN aidw.project_settings s ON s."ProjectId" = t."ProjectId"
    WHERE t."State" IN ('AwaitingPlanApproval', 'AwaitingDiffApproval', 'AwaitingPrApproval')
      AND t."StateEnteredAt" + make_interval(days => coalesce((s."Settings" ->> 'approvalExpiryDays')::int, 7)) < p_now
    LIMIT least(greatest(coalesce(p_limit, 200), 1), 500)
$$;

CREATE OR REPLACE FUNCTION aidw.queued_tasks(p_limit integer DEFAULT 500)
RETURNS TABLE (task_id uuid, project_id uuid, queued_at timestamptz)
LANGUAGE sql STABLE SECURITY DEFINER
SET search_path = pg_catalog, pg_temp
AS $$
    SELECT t."Id", t."ProjectId", t."StateEnteredAt"
    FROM aidw.dev_tasks t
    JOIN aidw.projects p ON p."Id" = t."ProjectId"
    WHERE t."State" = 'Queued' AND p."Status" = 'Active'
    ORDER BY t."StateEnteredAt"
    LIMIT least(greatest(coalesce(p_limit, 500), 1), 500)
$$;

CREATE OR REPLACE FUNCTION aidw.active_counts()
RETURNS TABLE (project_id uuid, active integer)
LANGUAGE sql STABLE SECURITY DEFINER
SET search_path = pg_catalog, pg_temp
AS $$
    SELECT t."ProjectId", count(*)::int
    FROM aidw.dev_tasks t
    WHERE t."State" IN ('PreparingBaseline', 'Planning', 'Coding', 'Testing', 'Reviewing', 'Publishing')
    GROUP BY t."ProjectId"
$$;

CREATE OR REPLACE FUNCTION aidw.project_max_active()
RETURNS TABLE (project_id uuid, max_active integer)
LANGUAGE sql STABLE SECURITY DEFINER
SET search_path = pg_catalog, pg_temp
AS $$
    SELECT s."ProjectId", coalesce((s."Settings" ->> 'maxActiveWorkflows')::int, 2)
    FROM aidw.project_settings s
$$;

-- Returns project names and roles for one user. Called by the Api with the signed-in user's ID (decision D6).
CREATE OR REPLACE FUNCTION aidw.memberships(p_user_id uuid)
RETURNS TABLE (project_id uuid, key text, name text, status text, role text)
LANGUAGE sql STABLE SECURITY DEFINER
SET search_path = pg_catalog, pg_temp
AS $$
    SELECT p."Id", p."Key"::text, p."Name"::text, p."Status"::text, m."Role"::text
    FROM aidw.project_members m
    JOIN aidw.projects p ON p."Id" = m."ProjectId"
    WHERE m."UserId" = p_user_id
    ORDER BY p."Name"
$$;

-- ---- Ownership and execute rights ----
ALTER FUNCTION aidw.recover_candidates(timestamptz, integer) OWNER TO aidw_platform;
ALTER FUNCTION aidw.expired_approvals(timestamptz, integer) OWNER TO aidw_platform;
ALTER FUNCTION aidw.queued_tasks(integer) OWNER TO aidw_platform;
ALTER FUNCTION aidw.active_counts() OWNER TO aidw_platform;
ALTER FUNCTION aidw.project_max_active() OWNER TO aidw_platform;
ALTER FUNCTION aidw.memberships(uuid) OWNER TO aidw_platform;

REVOKE CREATE ON SCHEMA aidw FROM aidw_platform;

REVOKE ALL ON FUNCTION aidw.recover_candidates(timestamptz, integer) FROM PUBLIC;
REVOKE ALL ON FUNCTION aidw.expired_approvals(timestamptz, integer) FROM PUBLIC;
REVOKE ALL ON FUNCTION aidw.queued_tasks(integer) FROM PUBLIC;
REVOKE ALL ON FUNCTION aidw.active_counts() FROM PUBLIC;
REVOKE ALL ON FUNCTION aidw.project_max_active() FROM PUBLIC;
REVOKE ALL ON FUNCTION aidw.memberships(uuid) FROM PUBLIC;

GRANT EXECUTE ON FUNCTION aidw.recover_candidates(timestamptz, integer) TO aidw_app;
GRANT EXECUTE ON FUNCTION aidw.expired_approvals(timestamptz, integer) TO aidw_app;
GRANT EXECUTE ON FUNCTION aidw.queued_tasks(integer) TO aidw_app;
GRANT EXECUTE ON FUNCTION aidw.active_counts() TO aidw_app;
GRANT EXECUTE ON FUNCTION aidw.project_max_active() TO aidw_app;
GRANT EXECUTE ON FUNCTION aidw.memberships(uuid) TO aidw_app;
