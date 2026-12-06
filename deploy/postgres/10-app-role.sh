#!/bin/sh
# Runs once, when the PostgreSQL volume is created (docker-entrypoint-initdb.d). Creates the login of the API and the Worker as a
# member of pingra_app, which owns nothing, so that row level security applies to it (ADR 0020). The tables and their privileges
# come from the migrations, which run as POSTGRES_USER, the owner.
# For a volume that already exists, run the same statements once by hand (README, "Database roles").
set -eu
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
  -v app_user="$PINGRA_APP_DB_USER" -v app_password="$PINGRA_APP_DB_PASSWORD" <<'EOSQL'
SELECT 'CREATE ROLE pingra_app NOLOGIN' WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'pingra_app') \gexec
SELECT format('CREATE ROLE %I LOGIN IN ROLE pingra_app PASSWORD %L', :'app_user', :'app_password')
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'app_user') \gexec
EOSQL
