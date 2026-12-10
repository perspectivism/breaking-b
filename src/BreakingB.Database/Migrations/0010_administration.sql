-- Administration (spec section 11): license texts, attestations, uploaded CPT descriptions and their removal.

-- The license text a license page shows, kept verbatim so an Admin reads exactly what they accept (CPT-04, ING-21).
-- Ingestion stores it when it reads the page; it is the license's terms, never CPT content.
CREATE TABLE release.license_text (
  sha256 text PRIMARY KEY CHECK (sha256 ~ '^[0-9a-f]{64}$'),
  source_url text NOT NULL,
  body text NOT NULL CHECK (length(body) BETWEEN 1 AND 200000),
  first_read_at timestamptz NOT NULL DEFAULT now(),
  last_read_at timestamptz NOT NULL DEFAULT now()
);

-- Defaults let ingestion change any release table; a license text is only ever added or seen again.
REVOKE UPDATE, DELETE ON release.license_text FROM ingestion_writer;
GRANT UPDATE (last_read_at) ON release.license_text TO ingestion_writer;
GRANT SELECT ON release.license_text TO app_reader, people_reader;

-- An acceptance records what was confirmed, for which use, and any end date the license itself states (CPT-03, CPT-04).
ALTER TABLE ops.license_acceptance
  ADD COLUMN purpose text NOT NULL DEFAULT 'download' CHECK (purpose IN ('download', 'upload')),
  ADD COLUMN statements text[] NOT NULL DEFAULT '{}',
  ADD COLUMN ends_on date,
  ADD COLUMN withdrawn_by text,
  ADD CONSTRAINT withdrawn_together CHECK ((withdrawn_by IS NULL) OR (withdrawn_at IS NOT NULL));

GRANT UPDATE (withdrawn_by) ON ops.license_acceptance TO ops_writer;

-- AI use of CPT (CPT-05): one line for each destination, under an accepted license.
CREATE TABLE ops.ai_attestation (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  acceptance_id uuid NOT NULL REFERENCES ops.license_acceptance,
  destination text NOT NULL CHECK (destination IN ('foundry', 'mcp', 'web_search')),
  statement text NOT NULL,
  accepted_by text NOT NULL,
  accepted_at timestamptz NOT NULL DEFAULT now(),
  withdrawn_at timestamptz,
  withdrawn_by text,
  CHECK ((withdrawn_by IS NULL) = (withdrawn_at IS NULL))
);

CREATE UNIQUE INDEX ON ops.ai_attestation (destination) WHERE withdrawn_at IS NULL;

GRANT SELECT ON ops.ai_attestation TO ops_reader, ops_writer, people_reader;
GRANT INSERT, UPDATE (withdrawn_at, withdrawn_by) ON ops.ai_attestation TO ops_writer;

-- An AMA data file an Admin uploaded (CPT-03). Its edition year is a label, never an end date.
CREATE TABLE ops.cpt_upload (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  acceptance_id uuid NOT NULL REFERENCES ops.license_acceptance,
  file_name text NOT NULL CHECK (length(file_name) BETWEEN 1 AND 255),
  sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
  edition_year int NOT NULL CHECK (edition_year BETWEEN 1966 AND 2200),
  descriptions int NOT NULL CHECK (descriptions >= 0),
  uploaded_by text NOT NULL,
  uploaded_at timestamptz NOT NULL DEFAULT now()
);

GRANT SELECT ON ops.cpt_upload TO ops_reader, ops_writer;
GRANT INSERT, DELETE ON ops.cpt_upload TO ops_writer;

-- The uploaded descriptions, added to CMS's and searched with them (CPT-03, CODE-05). People cannot read them
-- through db-connect.sh: they are licensed content.
CREATE TABLE search.cpt_description (
  upload_id uuid NOT NULL REFERENCES ops.cpt_upload ON DELETE CASCADE,
  code text NOT NULL CHECK (code ~ '^[0-9]{4}[0-9A-Z]$'),
  type text NOT NULL CHECK (type IN ('long', 'medium', 'short')),
  body text NOT NULL CHECK (length(body) BETWEEN 1 AND 4000),
  PRIMARY KEY (upload_id, code, type)
);

CREATE INDEX ON search.cpt_description USING gin (body gin_trgm_ops);

REVOKE ALL ON search.cpt_description FROM people_reader, ingestion_writer;
REVOKE UPDATE ON search.cpt_description FROM ops_writer;

-- Removing all CPT content (CPT-06): the api records the request; ingestion carries out the part in its tables.
CREATE TABLE ops.cpt_removal (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  requested_by text NOT NULL,
  requested_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE release.cpt_removal_outcome (
  removal_id uuid PRIMARY KEY REFERENCES ops.cpt_removal,
  finished_at timestamptz NOT NULL DEFAULT now(),
  detail text NOT NULL
);

GRANT SELECT ON ops.cpt_removal TO ops_reader, ops_writer, people_reader;
GRANT INSERT ON ops.cpt_removal TO ops_writer;
REVOKE UPDATE, DELETE ON release.cpt_removal_outcome FROM ingestion_writer;
GRANT SELECT ON release.cpt_removal_outcome TO app_reader, people_reader;


-- Webhooks an Admin registers for notices (ADR 0017). The address is the only credential: no role that reads for
-- people or exports sees it, and the audit log keeps only its host.
CREATE TABLE ops.webhook (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  address text NOT NULL UNIQUE CHECK (address ~ '^https://' AND length(address) <= 2000),
  created_by text NOT NULL,
  created_at timestamptz NOT NULL DEFAULT now()
);

GRANT SELECT ON ops.webhook TO ops_reader, ops_writer;
GRANT INSERT, DELETE ON ops.webhook TO ops_writer;

-- When ingestion has delivered a notice to every webhook, or given up after a day.
ALTER TABLE release.notice ADD COLUMN sent_at timestamptz;

-- An Admin turns down a mapping pack's or an edit's definition (ADM-05); it is kept, never used.
ALTER TABLE ops.definition_version
  ADD COLUMN rejected_by text,
  ADD COLUMN rejected_at timestamptz,
  ADD CHECK ((rejected_by IS NULL) = (rejected_at IS NULL)),
  ADD CHECK (approved_at IS NULL OR rejected_at IS NULL);
GRANT UPDATE (rejected_by, rejected_at) ON ops.definition_version TO ops_writer;

-- A CMS file an Admin supplied for a held release that has none (ING-21). Ingestion reads it like a download, with the
-- same checks and under the same acceptance, then deletes it. A file that may hold CPT rows is taken only while a CPT
-- license holds (CPT-09), and no role that reads for people sees it.
ALTER TABLE ops.release_command DROP CONSTRAINT release_command_action_check,
  ADD CONSTRAINT release_command_action_check CHECK (action IN ('approve', 'import', 'load', 'reject', 'retry', 'roll_back', 'trial'));

-- A trial reads a held release's archived file with a definition that waits for an Admin, and runs its checks without
-- changing the release (ING-17, ADM-05). Its outcome is the command's.
ALTER TABLE ops.release_command
  ADD COLUMN definition_id uuid REFERENCES ops.definition_version,
  ADD CHECK ((action = 'trial') = (definition_id IS NOT NULL));

CREATE TABLE ops.release_import (
  command_id uuid PRIMARY KEY REFERENCES ops.release_command,
  file_name text NOT NULL CHECK (length(file_name) BETWEEN 1 AND 255),
  sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
  content bytea NOT NULL
);

GRANT INSERT ON ops.release_import TO ops_writer;
GRANT SELECT, DELETE ON ops.release_import TO ingestion_writer;
