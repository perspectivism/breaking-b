-- Evaluation scores (AI-08, AI-12): one row for each measure of a run of the evaluation sets, with the deployment and
-- model each role used. Only Breaking B's own counts are kept, never what a model or a search returned.
CREATE TABLE ops.ai_evaluation (
  run_id uuid NOT NULL,
  run_at timestamptz NOT NULL,
  set_name text NOT NULL,
  metric text NOT NULL,
  role text NOT NULL CHECK (role IN ('embeddings', 'explanations', 'proposals')),
  deployment text NOT NULL,
  model text NOT NULL,
  model_version text,
  passed int NOT NULL CHECK (passed >= 0),
  total int NOT NULL CHECK (total >= passed),
  pass_at numeric(4, 3) CHECK (pass_at BETWEEN 0 AND 1),
  PRIMARY KEY (run_id, metric)
);

GRANT SELECT ON ops.ai_evaluation TO ledger_writer, ops_reader, people_reader;
GRANT INSERT ON ops.ai_evaluation TO ledger_writer;
