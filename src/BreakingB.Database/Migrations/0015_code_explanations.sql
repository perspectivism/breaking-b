-- Plain-language explanations of code descriptions (AI-14), one per code, description, release and prompt version, with
-- the model that wrote it (AI-08). Never a description: shown beside the original, labeled as AI (OBJ-06).
CREATE TABLE search.code_explanation (
  code text NOT NULL,
  description_sha256 text NOT NULL CHECK (description_sha256 ~ '^[0-9a-f]{64}$'),
  release_id uuid NOT NULL REFERENCES release.release ON DELETE CASCADE,
  prompt_version text NOT NULL,
  deployment text NOT NULL,
  model_version text,
  text text NOT NULL CHECK (length(text) BETWEEN 1 AND 1000),
  created_at timestamptz NOT NULL,
  PRIMARY KEY (code, description_sha256, release_id, prompt_version)
);
