-- The CPT modifiers that trigger a payment rule (ADR 0021). Ingestion reads them from CMS's manuals while CPT content
-- is enabled; an Admin confirms them. Both are CPT content: people cannot read them through db-connect.sh, and
-- removing CPT content deletes them (CPT-06).

-- What a version of a manual says, for each rule: the modifiers found and the words that name them. A rule whose words
-- were not found has no modifiers and no words.
CREATE TABLE release.payment_modifier_reading (
  version_id uuid NOT NULL REFERENCES release.document_version,
  role text NOT NULL CHECK (role ~ '^[a-z][a-z0-9.-]*$'),
  modifiers text[] NOT NULL CHECK (array_position(modifiers, NULL) IS NULL),
  words text CHECK (length(words) <= 2000),
  section text,
  page int CHECK (page > 0),
  read_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (version_id, role),
  CHECK ((words IS NULL) = (cardinality(modifiers) = 0))
);

REVOKE ALL ON release.payment_modifier_reading FROM people_reader, app_reader;
REVOKE UPDATE ON release.payment_modifier_reading FROM ingestion_writer;
GRANT SELECT ON release.payment_modifier_reading TO ops_reader, ops_writer;

-- The confirmed list: one row per rule, with the manual's modifiers as they were when confirmed, and the Admin's when
-- they differ. An empty list says the rule has no modifier. Percentages are in the code, never here.
CREATE TABLE ops.payment_modifier (
  role text PRIMARY KEY CHECK (role ~ '^[a-z][a-z0-9.-]*$'),
  modifiers text[] NOT NULL CHECK (array_position(modifiers, NULL) IS NULL),
  cms_modifiers text[] NOT NULL CHECK (array_position(cms_modifiers, NULL) IS NULL),
  version_id uuid REFERENCES release.document_version,
  confirmed_by text NOT NULL,
  confirmed_at timestamptz NOT NULL DEFAULT now()
);

GRANT SELECT ON ops.payment_modifier TO ops_reader;
GRANT SELECT, INSERT, UPDATE, DELETE ON ops.payment_modifier TO ops_writer;
GRANT DELETE ON release.payment_modifier_reading TO ops_writer;

-- What pricing sees: the confirmed modifiers while CPT content is enabled, and nothing otherwise (CPT-10).
CREATE VIEW release.payment_modifier AS
  SELECT m.role, m.modifiers FROM ops.payment_modifier m
  WHERE coalesce((SELECT value ->> 'mode' FROM ops.setting WHERE key = 'cpt'), 'none') <> 'none';

REVOKE ALL ON release.payment_modifier FROM people_reader;
