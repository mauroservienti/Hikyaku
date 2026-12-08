#!/bin/sh
# Runs once, when the PostgreSQL volume is created. The schema belongs to POSTGRES_USER, the login hikyaku-setup
# uses. hikyaku_app, the login Hikyaku runs with, can only read and write the tables that setup creates in it.
set -eu
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
  -v password="$(cat /run/secrets/app-database-password)" <<'SQL'
CREATE ROLE hikyaku_app LOGIN PASSWORD :'password';
CREATE SCHEMA IF NOT EXISTS hikyaku;
GRANT USAGE ON SCHEMA hikyaku TO hikyaku_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA hikyaku GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO hikyaku_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA hikyaku GRANT USAGE, SELECT ON SEQUENCES TO hikyaku_app;
SQL
