-- Payment reconciliation (RCN-01 to RCN-05): 835 remittance files attached to an 837 job. Of each file, only the
-- fields reconciliation uses are kept (ADR 0009, ADR 0042), with the report made from them, until the job goes.

-- One row per attached 835 file: each transaction's total payment and provider-level adjustments, shown apart and
-- never allocated to claims (RCN-02).
CREATE TABLE job.remittance_file (
  job_id uuid NOT NULL REFERENCES job.job ON DELETE CASCADE,
  file int NOT NULL CHECK (file > 0),
  attached_at timestamptz NOT NULL,
  payments jsonb NOT NULL,
  claims_read int NOT NULL CHECK (claims_read >= 0),
  claims_skipped int NOT NULL CHECK (claims_skipped >= 0),
  -- A keyed digest of the file's bytes, with the job's own random key, so attaching the same file again keeps one
  -- copy (API-03, ADR 0009); null while the file is read.
  digest bytea CHECK (length(digest) = 32),
  PRIMARY KEY (job_id, file)
);

-- One row per remittance claim read: its control number, treated as PHI (BULK-05), and the fields reconciliation
-- uses; or, for a claim that could not be used, only its position and why.
CREATE TABLE job.remittance_claim (
  job_id uuid NOT NULL,
  file int NOT NULL,
  claim int NOT NULL CHECK (claim > 0),
  control_number text CHECK (length(control_number) <= 38),
  fields jsonb,
  skipped jsonb,
  PRIMARY KEY (job_id, file, claim),
  FOREIGN KEY (job_id, file) REFERENCES job.remittance_file ON DELETE CASCADE,
  CHECK ((fields IS NULL) <> (skipped IS NULL)),
  CHECK ((control_number IS NULL) = (fields IS NULL))
);

-- The reconciliation of a job's remittances: queued when a file is attached or the publication cutoff changes, run
-- by a worker once the job is complete, under a lease like the job's (BULK-10).
CREATE TABLE job.reconciliation (
  job_id uuid PRIMARY KEY REFERENCES job.job ON DELETE CASCADE,
  state text NOT NULL CHECK (state IN ('queued', 'running', 'complete', 'failed')),
  -- Compare with the releases published by this day (ING-19); null for the job's own bundle.
  published_as_of date,
  queued_at timestamptz NOT NULL,
  started_at timestamptz,
  finished_at timestamptz,
  lease_number int NOT NULL DEFAULT 0,
  lease_expires timestamptz,
  attempts int NOT NULL DEFAULT 0 CHECK (attempts >= 0),
  failure text
);

-- One row per report line: a matched pair, a remittance line without a priced line, or a priced line without a
-- remittance line (RCN-02).
CREATE TABLE job.reconciliation_line (
  job_id uuid NOT NULL REFERENCES job.reconciliation ON DELETE CASCADE,
  row_number int NOT NULL CHECK (row_number > 0),
  -- matched, priced (a priced line alone), remittance (a remittance line alone) or skipped (a remittance claim not read).
  kind text NOT NULL CHECK (kind IN ('matched', 'priced', 'remittance', 'skipped')),
  status text NOT NULL,
  result jsonb NOT NULL,
  PRIMARY KEY (job_id, row_number)
);

-- Pages filtered by status or by kind, in report order (ReconciliationPlanTests).
CREATE INDEX reconciliation_line_status ON job.reconciliation_line (job_id, status, row_number);
CREATE INDEX reconciliation_line_kind ON job.reconciliation_line (job_id, kind, row_number);

-- The autoscaler also counts reconciliations a worker should start for: queued ones whose job is complete, and
-- running ones whose lease expired.
GRANT SELECT (id) ON job.job TO queue_reader;
GRANT SELECT (job_id, state, lease_expires) ON job.reconciliation TO queue_reader;

CREATE OR REPLACE VIEW job.waiting AS
  SELECT
    (SELECT count(*) FROM job.job
      WHERE expires_at > now() AND (state = 'queued' OR (state = 'running' AND lease_expires <= now())))
    + (SELECT count(*) FROM job.reconciliation r JOIN job.job j ON j.id = r.job_id
      WHERE j.expires_at > now() AND j.state = 'complete'
        AND (r.state = 'queued' OR (r.state = 'running' AND r.lease_expires <= now()))) AS jobs;
