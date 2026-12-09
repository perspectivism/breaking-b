-- The data catalog, load queue and change handling (ING-07, ING-14 to ING-18, ING-21 to ING-23).

ALTER TABLE release.dataset
  ADD checked_at timestamptz,
  ADD depends_on text[] NOT NULL DEFAULT '{}',
  -- Whether this version can read its files, and whether its terms permit fetching them (ING-20).
  ADD loadable boolean NOT NULL DEFAULT false,
  ADD may_retrieve boolean NOT NULL DEFAULT false;

-- What the publisher's page says about a release. Listing downloads nothing.
ALTER TABLE release.release
  ADD year int NOT NULL,
  ADD month int CHECK (month BETWEEN 1 AND 12),
  ADD stated_year int,
  ADD landing_url text NOT NULL,
  ADD link text NOT NULL,
  ADD file_url text,
  ADD needs_license boolean NOT NULL DEFAULT false,
  ADD last_listed_at timestamptz NOT NULL DEFAULT now(),
  ADD held_detail text,
  -- The source definition last used to read it.
  ADD definition_version int,
  -- Set on a rejected release whose file is another release's (ING-02).
  ADD duplicate_of uuid REFERENCES release.release,
  ADD CHECK (held_reason IN ('approval', 'error', 'file', 'layout', 'license', 'link', 'terms', 'validation')),
  ADD CHECK (held_reason IS NULL OR held_detail IS NOT NULL);

CREATE INDEX ON release.release (dataset_id, year);

-- The publisher's caching headers, to ask politely whether a file changed (ING-09).
ALTER TABLE release.artifact ADD etag text, ADD last_modified timestamptz;

-- Where each field was found in a file: its published name and position (EXP-03). A fixed-width
-- field's position is its first character; otherwise it is the column's number.
CREATE TABLE release.source_field (
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  table_name text NOT NULL,
  member text NOT NULL,
  field text NOT NULL,
  published_name text NOT NULL,
  position int NOT NULL CHECK (position > 0),
  length int,
  PRIMARY KEY (artifact_id, table_name, field)
);

CREATE TABLE release.layout_diff (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  release_id uuid NOT NULL REFERENCES release.release,
  at timestamptz NOT NULL DEFAULT now(),
  diff jsonb NOT NULL
);

-- What Admins should know. A notice is resolved when its cause is gone.
CREATE TABLE release.notice (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  at timestamptz NOT NULL DEFAULT now(),
  kind text NOT NULL CHECK (kind IN ('held', 'landing_page', 'mapping_pack')),
  dataset_id text REFERENCES release.dataset,
  release_id uuid REFERENCES release.release,
  message text NOT NULL,
  resolved_at timestamptz
);

CREATE INDEX ON release.notice (at) WHERE resolved_at IS NULL;

CREATE TABLE ops.setting (
  key text PRIMARY KEY,
  value jsonb NOT NULL,
  updated_at timestamptz NOT NULL DEFAULT now(),
  updated_by text NOT NULL
);

CREATE TABLE ops.audit_entry (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  at timestamptz NOT NULL DEFAULT now(),
  actor text NOT NULL,
  action text NOT NULL,
  subject text NOT NULL,
  old_value jsonb,
  new_value jsonb
);

-- What people ask of a release. The web app records it; ingestion carries it out.
CREATE TABLE ops.release_command (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  release_id uuid NOT NULL REFERENCES release.release,
  action text NOT NULL CHECK (action IN ('approve', 'load', 'reject', 'retry', 'roll_back')),
  requested_by text NOT NULL,
  requested_at timestamptz NOT NULL DEFAULT now(),
  -- An approval names the file that was reviewed, and the release's last step at that time.
  sha256 text,
  reviewed_event bigint REFERENCES release.release_event,
  CHECK ((action = 'approve') = (sha256 IS NOT NULL)),
  CHECK ((action = 'approve') = (reviewed_event IS NOT NULL))
);

CREATE TABLE release.command_outcome (
  command_id uuid PRIMARY KEY REFERENCES ops.release_command,
  finished_at timestamptz NOT NULL DEFAULT now(),
  succeeded boolean NOT NULL,
  detail text NOT NULL
);

-- Source definitions from mapping packs and Admins. Approved ones replace the built-in definition
-- of the same dataset when their version is higher.
CREATE TABLE ops.definition_version (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  dataset_id text NOT NULL,
  version int NOT NULL CHECK (version > 0),
  source text NOT NULL CHECK (source IN ('foundry', 'manual', 'mapping_pack')),
  source_detail text NOT NULL,
  content text NOT NULL,
  created_by text NOT NULL,
  created_at timestamptz NOT NULL DEFAULT now(),
  approved_by text,
  approved_at timestamptz,
  UNIQUE (dataset_id, version, source, source_detail),
  CHECK ((approved_by IS NULL) = (approved_at IS NULL))
);

CREATE UNIQUE INDEX ON ops.definition_version (dataset_id, version) WHERE approved_at IS NOT NULL;

-- License texts an Admin accepted (CPT-04). Withdrawn, not deleted.
CREATE TABLE ops.license_acceptance (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  text_sha256 text NOT NULL CHECK (text_sha256 ~ '^[0-9a-f]{64}$'),
  source_url text NOT NULL,
  accepted_by text NOT NULL,
  accepted_at timestamptz NOT NULL DEFAULT now(),
  withdrawn_at timestamptz
);

-- The releases in use, and the dates of service each one prices: of two that cover a date, the one
-- whose link states the year, as for end-of-year files (GEO-01), or else the one listed later. A
-- correction has its original's place in that order, which is the order of the first revisions' IDs.
-- With a cutoff, as the publisher had them that day (ING-19).
CREATE FUNCTION release.active_releases(cutoff date DEFAULT 'infinity')
RETURNS TABLE (id uuid, dataset_id text, name text, listed uuid, service_dates daterange, serves datemultirange)
LANGUAGE sql STABLE AS $$
  WITH known AS (
    SELECT r.*, original.id AS listed, original.stated_year IS NOT NULL AS stated FROM release.release r
    JOIN release.release original ON (original.dataset_id, original.name, original.revision) = (r.dataset_id, r.name, 1)
    WHERE r.status = 'published' AND coalesce(r.publisher_date, (r.first_observed_at AT TIME ZONE 'UTC')::date) <= cutoff),
  served AS (
    SELECT known.id, known.dataset_id, known.name, known.listed, known.service_dates,
      known.service_dates::datemultirange - coalesce((
        SELECT range_agg(newer.service_dates) FROM known newer
        WHERE newer.dataset_id = known.dataset_id AND (newer.stated, newer.listed, newer.revision) > (known.stated, known.listed, known.revision)), '{}') AS serves
    FROM known)
  SELECT * FROM served WHERE NOT isempty(served.serves)
$$;

REVOKE UPDATE, DELETE ON release.layout_diff, release.source_field, release.command_outcome FROM ingestion_writer;
REVOKE DELETE ON release.notice FROM ingestion_writer;

GRANT SELECT ON ops.setting, ops.release_command, ops.definition_version, ops.license_acceptance TO ops_reader, ops_writer;
GRANT SELECT ON ops.setting, ops.release_command, ops.definition_version, ops.license_acceptance, ops.audit_entry TO people_reader;
GRANT INSERT, UPDATE ON ops.setting TO ops_writer;
GRANT SELECT, INSERT ON ops.audit_entry TO ops_writer;
GRANT INSERT ON ops.release_command, ops.definition_version, ops.license_acceptance TO ops_writer;
GRANT UPDATE (approved_by, approved_at) ON ops.definition_version TO ops_writer;
GRANT UPDATE (withdrawn_at) ON ops.license_acceptance TO ops_writer;

-- Ingestion stores the mapping packs it downloads.
GRANT USAGE ON SCHEMA ops TO ingestion_writer;
GRANT INSERT ON ops.definition_version TO ingestion_writer;
