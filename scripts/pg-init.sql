-- Runs once when the Docker database is first created.
-- The application connects as "aidw", which is NOT a superuser: superusers skip row-level security.
CREATE ROLE aidw LOGIN PASSWORD 'aidw';
CREATE DATABASE aidw OWNER aidw;
