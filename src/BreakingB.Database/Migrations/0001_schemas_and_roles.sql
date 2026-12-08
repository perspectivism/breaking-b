-- Schema areas (DB-01) and group roles (DB-06). Logins are members of the
-- roles; the roles themselves cannot sign in.

CREATE EXTENSION IF NOT EXISTS btree_gist;
CREATE EXTENSION IF NOT EXISTS pg_trgm;
CREATE EXTENSION IF NOT EXISTS vector;

CREATE SCHEMA release;
CREATE SCHEMA ref;
CREATE SCHEMA staging;
CREATE SCHEMA ops;
CREATE SCHEMA job;
CREATE SCHEMA search;

-- Roles belong to the server, so another database may already have made them.
DO $$
DECLARE
  role_name text;
BEGIN
  FOREACH role_name IN ARRAY ARRAY['app_reader', 'ingestion_writer', 'jobs_writer', 'ledger_writer',
                                   'migrator', 'ops_reader', 'ops_writer', 'people_reader']
  LOOP
    BEGIN
      EXECUTE format('CREATE ROLE %I NOLOGIN', role_name);
    EXCEPTION WHEN duplicate_object OR unique_violation THEN
      NULL;
    END;
  END LOOP;
END
$$;

REVOKE ALL ON SCHEMA public FROM PUBLIC;

GRANT USAGE ON SCHEMA release, ref TO app_reader, ingestion_writer, people_reader;
GRANT USAGE, CREATE ON SCHEMA staging TO ingestion_writer;
GRANT USAGE ON SCHEMA staging TO people_reader;
GRANT USAGE ON SCHEMA search TO app_reader, ingestion_writer, ops_writer, people_reader;
GRANT USAGE ON SCHEMA ops TO ops_reader, ops_writer, ledger_writer, people_reader;
GRANT USAGE ON SCHEMA job TO jobs_writer;

-- pgvector and pg_trgm live in public.
GRANT USAGE ON SCHEMA public TO app_reader, ingestion_writer, jobs_writer, ops_writer, people_reader;

ALTER DEFAULT PRIVILEGES IN SCHEMA release, ref GRANT SELECT ON TABLES TO app_reader, people_reader;
ALTER DEFAULT PRIVILEGES IN SCHEMA release, ref
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO ingestion_writer;
ALTER DEFAULT PRIVILEGES IN SCHEMA search GRANT SELECT ON TABLES TO app_reader, people_reader;
ALTER DEFAULT PRIVILEGES IN SCHEMA search
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO ingestion_writer, ops_writer;
ALTER DEFAULT PRIVILEGES IN SCHEMA job GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO jobs_writer;

-- Tables in ops differ too much for defaults: each migration grants its own.
