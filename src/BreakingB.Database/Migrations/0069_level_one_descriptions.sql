-- CMS's descriptions of Level I codes (CPT-02), read from the physician and clinical laboratory fee schedules only while
-- a CPT license is accepted, for search, display and AI explanations. The physician file has a short description of every
-- code it lists; the laboratory file has a short and a long one. Search shows them for a code an uploaded AMA file lacks.
CREATE TABLE ref.level_one_description (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL CHECK (code ~ '^[0-9]{4}[0-9A-Z]$'),
  modifier text NOT NULL,
  short_description text,
  long_description text,
  search_words tsvector GENERATED ALWAYS AS
    (to_tsvector('english'::regconfig, coalesce(long_description, '') || ' ' || coalesce(short_description, ''))) STORED,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL
);

-- One index for each kind of match a search makes, and one to read a release's rows (SearchPlanTests).
CREATE INDEX ON ref.level_one_description (release_id);
CREATE INDEX ON ref.level_one_description (code text_pattern_ops);
CREATE INDEX ON ref.level_one_description USING gin (search_words);
CREATE INDEX ON ref.level_one_description USING gin ((coalesce(long_description, '') || ' ' || coalesce(short_description, '')) gin_trgm_ops);

-- People cannot read them through db-connect.sh: they are licensed content, as uploaded descriptions are.
REVOKE ALL ON ref.level_one_description FROM people_reader;

-- An uploaded description keeps its words, as CMS's do, so a search ranks thousands of matches without stemming each again.
-- Locks: this rewrites the table, up to 200,000 rows a file, while searches wait.
ALTER TABLE search.cpt_description ADD COLUMN search_words tsvector GENERATED ALWAYS AS (to_tsvector('english'::regconfig, body)) STORED;
CREATE INDEX ON search.cpt_description USING gin (search_words);
DROP INDEX search.cpt_description_to_tsvector_idx;

-- Vectors of licensed descriptions, for search by meaning (CODE-05): Level I, uploaded or CMS's, embedded only while the AI
-- use of CPT covers Foundry (CPT-05), and dental ones only under the ADA license (CPT-11). They are apart from CMS's own so
-- that they can be found by code and deleted when a permission ends or the content is removed (CPT-06, CPT-10).
CREATE TABLE search.licensed_code_embedding (
  index_id uuid NOT NULL REFERENCES search.embedding_index ON DELETE CASCADE,
  code text NOT NULL CHECK (code ~ '^([0-9]{4}[0-9A-Z]|D[0-9]{4})$'),
  text_sha256 text NOT NULL CHECK (text_sha256 ~ '^[0-9a-f]{64}$'),
  embedding halfvec(1536) NOT NULL,
  PRIMARY KEY (index_id, code, text_sha256)
);

-- Kept in the row, so the planner counts what reading every vector costs and chooses the index.
ALTER TABLE search.licensed_code_embedding ALTER embedding SET STORAGE PLAIN;

-- An edition of the uploaded file and CMS's files hold tens of thousands of texts, too many to compare one by one (DB-03).
CREATE INDEX ON search.licensed_code_embedding USING hnsw (embedding halfvec_cosine_ops);

GRANT SELECT, INSERT, DELETE ON search.licensed_code_embedding TO ingestion_writer;
REVOKE ALL ON search.licensed_code_embedding FROM people_reader;

-- The job that embeds descriptions reads the uploaded ones; it still writes none.
GRANT SELECT ON search.cpt_description TO ingestion_writer;

-- Whether a file's Level I descriptions were read with its Level I rows. A file published before this migration was read
-- without them, so the next check reads it again (Pipeline.FetchIfReplacedAsync).
ALTER TABLE release.artifact ADD COLUMN level_one_descriptions boolean NOT NULL DEFAULT false;

-- An explanation can be of an uploaded description (AI-14), which has no release: it goes with its upload.
ALTER TABLE search.code_explanation
  DROP CONSTRAINT code_explanation_pkey,
  ALTER COLUMN release_id DROP NOT NULL,
  ADD COLUMN upload_id uuid REFERENCES ops.cpt_upload ON DELETE CASCADE,
  ADD CONSTRAINT code_explanation_one_source CHECK ((release_id IS NULL) <> (upload_id IS NULL)),
  ADD CONSTRAINT code_explanation_once UNIQUE NULLS NOT DISTINCT (code, description_sha256, release_id, upload_id, prompt_version);
