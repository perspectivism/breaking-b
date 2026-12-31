-- Search by meaning compared a search with the vector of every Level II description, one by one (SRCH-03). The vectors
-- get what those of Level I have: half precision, kept in the row so that the planner counts what reading them all
-- costs, and an index of the closest ones (DB-03).
--
-- Storage applies only to rows as they are written, so the vectors are copied into a new table that takes the old one's
-- place. Code that still writes the full-precision type keeps working: PostgreSQL converts it.
--
-- Locks: searches by meaning and the job that embeds descriptions wait while the vectors are copied and indexed; the
-- time grows with their number.
-- The index is built by one process: several share memory, of which a container has 64 MB unless told otherwise, and the
-- build fails when that runs out. In 256 MB it holds every vector at once, which is what makes a build fast.
SET LOCAL max_parallel_maintenance_workers = 0;
SET LOCAL maintenance_work_mem = '256MB';

CREATE TABLE search.code_embedding_next (
  index_id uuid NOT NULL REFERENCES search.embedding_index ON DELETE CASCADE,
  text_sha256 text NOT NULL CHECK (text_sha256 ~ '^[0-9a-f]{64}$'),
  embedding halfvec(1536) NOT NULL,
  PRIMARY KEY (index_id, text_sha256)
);
ALTER TABLE search.code_embedding_next ALTER embedding SET STORAGE PLAIN;

LOCK TABLE search.code_embedding IN ACCESS EXCLUSIVE MODE;
INSERT INTO search.code_embedding_next SELECT index_id, text_sha256, embedding::halfvec FROM search.code_embedding;
DROP TABLE search.code_embedding;

ALTER TABLE search.code_embedding_next RENAME TO code_embedding;
ALTER TABLE search.code_embedding RENAME CONSTRAINT code_embedding_next_pkey TO code_embedding_pkey;
ALTER TABLE search.code_embedding RENAME CONSTRAINT code_embedding_next_index_id_fkey TO code_embedding_index_id_fkey;
ALTER TABLE search.code_embedding RENAME CONSTRAINT code_embedding_next_text_sha256_check TO code_embedding_text_sha256_check;
CREATE INDEX code_embedding_closest ON search.code_embedding USING hnsw (embedding halfvec_cosine_ops);
ANALYZE search.code_embedding;

GRANT SELECT, INSERT, UPDATE, DELETE ON search.code_embedding TO ingestion_writer;
