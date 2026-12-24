#!/bin/sh
# Runs once when the Docker database is first created: same roles and databases as scripts/db/bootstrap.sql.
# Development passwords only.
set -e
psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d postgres \
  -v owner_password="${AIDW_OWNER_PASSWORD:-aidw_owner_dev}" \
  -v app_password="${AIDW_APP_PASSWORD:-aidw_app_dev}" \
  -f /docker-entrypoint-initdb.d/bootstrap.sql.in
