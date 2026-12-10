-- Embeddings for semantic search (AI-02, DOC-01) and their model changes (AI-13). Each index is built by one
-- embedding model version; queries use the active one, and a new model builds its index beside it before switching.
-- This storage holds 1,536 dimensions; a model with another size gets its own tables.
CREATE TABLE search.embedding_index (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  deployment text NOT NULL CHECK (length(deployment) BETWEEN 1 AND 200),
  model text NOT NULL CHECK (length(model) BETWEEN 1 AND 200),
  -- The model and version Foundry said made the vectors; every vector in the index has it.
  model_version text CHECK (length(model_version) <= 200),
  dimensions int NOT NULL CHECK (dimensions = 1536),
  state text NOT NULL CHECK (state IN ('building', 'active', 'retired')),
  created_at timestamptz NOT NULL,
  activated_at timestamptz,
  retired_at timestamptz
);

-- At most one index answers queries, and at most one is being built.
CREATE UNIQUE INDEX embedding_index_active ON search.embedding_index (state) WHERE state IN ('active', 'building');

-- Passages without Level I content (DOC-02); passages that may hold it have no words to embed.
CREATE TABLE search.chunk_embedding (
  index_id uuid NOT NULL REFERENCES search.embedding_index ON DELETE CASCADE,
  version_id uuid NOT NULL,
  ordinal int NOT NULL,
  embedding vector(1536) NOT NULL,
  PRIMARY KEY (index_id, version_id, ordinal),
  FOREIGN KEY (version_id, ordinal) REFERENCES search.document_chunk ON DELETE CASCADE
);

-- Code descriptions, by a hash of the text, so a description loaded again in a later release is not embedded again.
CREATE TABLE search.code_embedding (
  index_id uuid NOT NULL REFERENCES search.embedding_index ON DELETE CASCADE,
  text_sha256 text NOT NULL CHECK (text_sha256 ~ '^[0-9a-f]{64}$'),
  embedding vector(1536) NOT NULL,
  PRIMARY KEY (index_id, text_sha256)
);

GRANT SELECT, INSERT, UPDATE, DELETE ON search.embedding_index, search.chunk_embedding, search.code_embedding TO ingestion_writer;
