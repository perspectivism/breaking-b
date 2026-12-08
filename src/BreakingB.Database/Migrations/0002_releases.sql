-- Releases and provenance (DB-01, ING-06, ING-18 to ING-20).

CREATE TABLE release.dataset (
  id text PRIMARY KEY CHECK (id ~ '^[a-z][a-z0-9-]*$'),
  title text NOT NULL
);

-- What the source's terms allow, as verified on a date (ING-20).
CREATE TABLE release.terms (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  source_url text NOT NULL,
  text_sha256 text CHECK (text_sha256 ~ '^[0-9a-f]{64}$'),
  verified_on date NOT NULL,
  verified_by text NOT NULL,
  may_retrieve boolean NOT NULL,
  may_store boolean NOT NULL,
  may_use boolean NOT NULL,
  may_serve_file boolean NOT NULL,
  needs_license boolean NOT NULL
);

CREATE TABLE release.release (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  dataset_id text NOT NULL REFERENCES release.dataset,
  name text NOT NULL,
  -- Files can be replaced under one name, so a name may repeat (ING-22).
  revision int NOT NULL DEFAULT 1 CHECK (revision > 0),
  status text NOT NULL DEFAULT 'discovered' CHECK (status IN (
    'discovered', 'downloaded', 'parsed', 'validated', 'staged', 'published',
    'held', 'rejected', 'rolled_back')),
  held_stage text CHECK (held_stage IN ('discovered', 'downloaded', 'parsed', 'validated', 'staged')),
  held_reason text,
  service_dates daterange CHECK (NOT isempty(service_dates)),
  publisher_date date,
  first_observed_at timestamptz,
  published_at timestamptz,
  created_at timestamptz NOT NULL DEFAULT now(),
  UNIQUE (dataset_id, name, revision),
  CHECK ((status = 'held') = (held_stage IS NOT NULL)),
  CHECK ((held_stage IS NULL) = (held_reason IS NULL)),
  CHECK (status NOT IN ('published', 'rolled_back') OR (published_at IS NOT NULL AND service_dates IS NOT NULL))
);

CREATE TABLE release.artifact (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  release_id uuid NOT NULL REFERENCES release.release,
  file_name text NOT NULL,
  landing_url text NOT NULL,
  download_url text,
  sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
  -- The archived copy's checksum, when CPT rows were removed (CPT-09).
  filtered_sha256 text CHECK (filtered_sha256 ~ '^[0-9a-f]{64}$'),
  byte_length bigint NOT NULL CHECK (byte_length > 0),
  supplied_by text NOT NULL CHECK (supplied_by IN ('download', 'import')),
  terms_id uuid NOT NULL REFERENCES release.terms,
  retrieved_at timestamptz NOT NULL,
  UNIQUE (release_id, sha256),
  CHECK (supplied_by = 'import' OR download_url IS NOT NULL)
);

-- Every step a release takes, with its cause and actor. Never changed.
CREATE TABLE release.release_event (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  release_id uuid NOT NULL REFERENCES release.release,
  at timestamptz NOT NULL DEFAULT now(),
  from_status text,
  to_status text NOT NULL,
  cause text NOT NULL,
  actor text NOT NULL
);

CREATE TABLE release.validation_result (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  release_id uuid NOT NULL REFERENCES release.release,
  at timestamptz NOT NULL DEFAULT now(),
  check_name text NOT NULL,
  passed boolean NOT NULL,
  detail text NOT NULL
);

-- How a release that differed from expectations was read (ING-18).
CREATE TABLE release.adaptation (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  release_id uuid NOT NULL REFERENCES release.release,
  at timestamptz NOT NULL DEFAULT now(),
  source text NOT NULL CHECK (source IN ('alias', 'mapping_pack', 'foundry', 'manual')),
  mapping_version text NOT NULL,
  approved_by text,
  detail text NOT NULL,
  CHECK (source NOT IN ('foundry', 'manual') OR approved_by IS NOT NULL)
);

-- The releases active at one moment (ING-19). The newest bundle is current.
CREATE TABLE release.bundle (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  created_at timestamptz NOT NULL DEFAULT now(),
  cause text NOT NULL
);

CREATE TABLE release.bundle_release (
  bundle_id bigint NOT NULL REFERENCES release.bundle,
  release_id uuid NOT NULL REFERENCES release.release,
  -- The dates of service it prices: its own, less those of newer releases of its dataset.
  serves datemultirange NOT NULL CHECK (NOT isempty(serves)),
  PRIMARY KEY (bundle_id, release_id)
);

-- History is added to, never rewritten.
REVOKE UPDATE, DELETE ON release.release_event, release.validation_result, release.adaptation,
  release.bundle, release.bundle_release FROM ingestion_writer;
REVOKE DELETE ON release.release, release.artifact, release.terms FROM ingestion_writer;
