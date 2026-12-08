-- CMS documents that answers can cite (DOC-01), and their passages. Passages that may hold licensed
-- content are listed without their words (CPT-09, DOC-02).

CREATE TABLE release.document (
  id text PRIMARY KEY,
  title text NOT NULL,
  checked_at timestamptz
);

CREATE TABLE release.document_version (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  document_id text NOT NULL REFERENCES release.document,
  url text NOT NULL,
  member text,
  publisher_version text,
  sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
  byte_length bigint NOT NULL CHECK (byte_length > 0),
  etag text,
  last_modified timestamptz,
  retrieved_at timestamptz NOT NULL,
  terms_id uuid NOT NULL REFERENCES release.terms,
  list_version int NOT NULL,
  level_one text NOT NULL CHECK (level_one IN ('absent', 'unknown')),
  replaced_at timestamptz
);

CREATE UNIQUE INDEX ON release.document_version (document_id) WHERE replaced_at IS NULL;

CREATE TABLE search.document_chunk (
  version_id uuid NOT NULL REFERENCES release.document_version,
  ordinal int NOT NULL,
  section text,
  heading text,
  first_page int NOT NULL,
  last_page int NOT NULL CHECK (last_page >= first_page),
  level_one text NOT NULL CHECK (level_one IN ('absent', 'unknown')),
  text text,
  PRIMARY KEY (version_id, ordinal),
  CHECK (level_one = 'unknown' OR text IS NOT NULL)
);

ALTER TABLE release.notice ADD document_id text REFERENCES release.document;
ALTER TABLE release.notice DROP CONSTRAINT notice_kind_check;
ALTER TABLE release.notice ADD CONSTRAINT notice_kind_check CHECK (kind IN ('document', 'held', 'landing_page', 'mapping_pack'));
REVOKE DELETE ON release.document, release.document_version FROM ingestion_writer;
