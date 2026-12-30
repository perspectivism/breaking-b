-- Search by meaning prepares itself (AI-02, ADR 0079): how the last run of its preparation went, and whether another is due.

-- One row: the run that is going, or the last one. Amounts are characters of text, since a passage takes much longer than
-- a short description. The problem is a code (Unavailable.Reason), never text from outside.
CREATE TABLE search.embedding_run (
  single boolean PRIMARY KEY DEFAULT true CHECK (single),
  state text NOT NULL CHECK (state IN ('running', 'done', 'stopped')),
  total bigint NOT NULL CHECK (total >= 0),
  done bigint NOT NULL CHECK (done >= 0),
  -- How much was done when the run began, so its speed can be told.
  began bigint NOT NULL CHECK (began >= 0),
  started_at timestamptz NOT NULL,
  updated_at timestamptz NOT NULL,
  problem text CHECK (length(problem) <= 100),
  -- search.embedding_inputs when the run began.
  inputs text NOT NULL
);

-- What decides which texts are prepared: the releases and documents in use, the AI and CPT settings, licenses and uploads.
-- A run keeps the value it began with, so a change while it runs is seen afterwards. The datasets are 'hcpcs' and those
-- SearchService names for Level I and dental descriptions; a test compares them.
CREATE VIEW search.embedding_inputs AS
  SELECT md5(concat_ws('|',
    (SELECT string_agg(id::text, ',' ORDER BY id) FROM release.release
      WHERE status = 'published' AND dataset_id IN ('clinical-lab', 'hcpcs', 'physician-fee-schedule')),
    (SELECT string_agg(id::text, ',' ORDER BY id) FROM release.document_version WHERE replaced_at IS NULL),
    (SELECT string_agg(updated_at::text, ',' ORDER BY key) FROM ops.setting WHERE key IN ('ai', 'cpt')),
    (SELECT concat(max(accepted_at), max(withdrawn_at)) FROM ops.license_acceptance),
    (SELECT concat(max(accepted_at), max(withdrawn_at)) FROM ops.ai_attestation),
    (SELECT string_agg(id::text, ',' ORDER BY id) FROM ops.cpt_upload))) AS inputs;

-- 1 when a run is due, else 0; the autoscaler reads it. A run that said nothing for 5 minutes has died. Each hour one
-- looks for a new model version and deletes what may no longer be kept, also while AI is off.
CREATE VIEW search.embedding_due AS
  SELECT (CASE
    WHEN r.state = 'running' AND r.updated_at > now() - interval '5 minutes' THEN 0
    WHEN r.state IS NULL OR r.updated_at <= now() - interval '1 hour' THEN 1
    WHEN NOT coalesce((SELECT (value ->> 'enabled')::boolean FROM ops.setting WHERE key = 'ai'), false) THEN 0
    WHEN r.state = 'running' OR r.inputs <> i.inputs THEN 1
    WHEN r.state = 'stopped' AND r.updated_at <= now() - interval '10 minutes' THEN 1
    ELSE 0 END)::bigint AS waiting
  FROM search.embedding_inputs i LEFT JOIN search.embedding_run r ON true;

GRANT USAGE ON SCHEMA search TO queue_reader;
GRANT SELECT ON search.embedding_due TO queue_reader;
