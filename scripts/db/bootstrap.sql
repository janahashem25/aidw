-- AIDW database bootstrap (batch B0). Run ONCE as the PostgreSQL superuser:
--
--   psql -U postgres -h localhost -v owner_password=CHANGE_ME -v app_password=CHANGE_ME -f scripts/db/bootstrap.sql
--
-- Creates three roles and two empty databases. It never touches the old "aidw" database.
--   aidw_owner    login; owns the schema; used ONLY by migration mode (--migrate)
--   aidw_app      login; runtime role for the Api and Worker; owns nothing in schema aidw
--   aidw_platform no login; owns the platform scan functions (see Sql/functions.sql)
-- Safe to re-run: existing roles and databases are kept (passwords are not changed).
--
-- Rollback:
--   DROP DATABASE aidw_sec; DROP DATABASE aidw_sec_test; DROP ROLE aidw_app, aidw_platform, aidw_owner;

\set ON_ERROR_STOP on

-- ---- Roles ----
SELECT format('CREATE ROLE aidw_owner LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD %L', :'owner_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'aidw_owner') \gexec

SELECT format('CREATE ROLE aidw_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOINHERIT PASSWORD %L', :'app_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'aidw_app') \gexec

SELECT 'CREATE ROLE aidw_platform NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS'
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'aidw_platform') \gexec

-- The owner may hand function ownership to aidw_platform. aidw_app is a member of nothing.
GRANT aidw_platform TO aidw_owner;

-- ---- Databases ----
SELECT 'CREATE DATABASE aidw_sec OWNER aidw_owner'
WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'aidw_sec') \gexec

SELECT 'CREATE DATABASE aidw_sec_test OWNER aidw_owner'
WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'aidw_sec_test') \gexec

REVOKE ALL ON DATABASE aidw_sec FROM PUBLIC;
REVOKE ALL ON DATABASE aidw_sec_test FROM PUBLIC;
GRANT CONNECT ON DATABASE aidw_sec TO aidw_app;
GRANT CONNECT ON DATABASE aidw_sec_test TO aidw_app;

-- ---- Schemas: aidw_sec ----
\connect aidw_sec
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA IF NOT EXISTS aidw AUTHORIZATION aidw_owner;
-- Hangfire holds no project data and upgrades its own tables, so the runtime role owns its schema (decision D3).
CREATE SCHEMA IF NOT EXISTS hangfire AUTHORIZATION aidw_app;

-- ---- Schemas: aidw_sec_test ----
\connect aidw_sec_test
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA IF NOT EXISTS aidw AUTHORIZATION aidw_owner;
CREATE SCHEMA IF NOT EXISTS hangfire AUTHORIZATION aidw_app;

\echo 'AIDW bootstrap complete: roles aidw_owner, aidw_app, aidw_platform; databases aidw_sec, aidw_sec_test.'
