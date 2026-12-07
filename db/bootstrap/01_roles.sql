-- 01_roles.sql – creates the two database roles and the database, once, on an empty cluster.
-- Runs as the PostgreSQL superuser through psql (deploy/setup.sh).
--
-- Passwords are never typed and never appear in a command line, a process list or this file.
-- They come from the secret files the setup script generated:
--   /run/secrets/db_owner_password, /run/secrets/db_app_password
--
--   life_owner  owns the schema and runs migrations. The running app never gets this login.
--   life_app    the app. No DDL, bound by row-level security on every table.

\set ON_ERROR_STOP on

\set owner_pw `cat /run/secrets/db_owner_password`
\set app_pw `cat /run/secrets/db_app_password`

SELECT length(:'owner_pw') >= 32 AND length(:'app_pw') >= 32 AND :'owner_pw' <> :'app_pw' AS passwords_ok \gset
\if :passwords_ok
\else
  DO $$ BEGIN RAISE EXCEPTION 'Refusing to create roles: each password needs at least 32 characters and the two must differ.'; END $$;
\endif

SET password_encryption = 'scram-sha-256';

CREATE ROLE life_owner LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION PASSWORD :'owner_pw';
CREATE ROLE life_app   LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD :'app_pw';

CREATE DATABASE life OWNER life_owner;
REVOKE ALL ON DATABASE life FROM PUBLIC;
GRANT CONNECT ON DATABASE life TO life_app;

\connect life
ALTER SCHEMA public OWNER TO life_owner;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO life_app;
