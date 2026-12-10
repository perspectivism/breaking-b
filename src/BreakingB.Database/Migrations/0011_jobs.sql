-- Bulk jobs (spec section 12, BULK-01 to BULK-11). Only the pricing inputs ADR 0009 lists are kept,
-- with what was priced from them, until the owner deletes the job or its retention ends (ADM-09).
-- The job schema is written only by jobs_writer; people_reader cannot read it.

CREATE TABLE job.job (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  -- The signed-in person or application identity that created it, and nothing else about them (BULK-06, BULK-09).
  owner text NOT NULL CHECK (length(owner) BETWEEN 1 AND 200),
  format text NOT NULL CHECK (format IN ('csv', '837p')),
  state text NOT NULL CHECK (state IN ('validating', 'rejected', 'review', 'queued', 'running', 'complete', 'failed')),
  -- Price lines as of a reference date when the requested date cannot be priced (ENG-12); off unless asked for.
  provisional boolean NOT NULL DEFAULT false,
  -- The data every line is priced with, pinned when the job is queued (ING-19).
  bundle_id bigint REFERENCES release.bundle,
  created_at timestamptz NOT NULL,
  queued_at timestamptz,
  started_at timestamptz,
  finished_at timestamptz,
  expires_at timestamptz NOT NULL,
  -- Leases (BULK-10): a write counts only while its lease number is current and unexpired.
  lease_number int NOT NULL DEFAULT 0,
  lease_expires timestamptz,
  attempts int NOT NULL DEFAULT 0 CHECK (attempts >= 0),
  -- Why a file was refused, for its owner, and why a job failed, for its owner and Admins; neither holds upload values.
  rejection text,
  failure text,
  claims_read int NOT NULL DEFAULT 0,
  lines_read int NOT NULL DEFAULT 0,
  claims_skipped int NOT NULL DEFAULT 0,
  claims_flagged int NOT NULL DEFAULT 0,
  lines_done int NOT NULL DEFAULT 0,
  -- A retry with the same Idempotency-Key is told from other inputs by a keyed digest of the upload; the key is
  -- random, belongs to this job only and goes with it (API-03, ADR 0009).
  upload_key bytea NOT NULL CHECK (length(upload_key) = 32),
  upload_digest bytea CHECK (length(upload_digest) = 32)
);

-- One row per service line read: its position, the approved pricing inputs and any original value the user edited
-- in review (EXP-09). The claim control number is treated as PHI (BULK-05).
CREATE TABLE job.job_input (
  job_id uuid NOT NULL REFERENCES job.job ON DELETE CASCADE,
  claim int NOT NULL CHECK (claim > 0),
  line int NOT NULL CHECK (line > 0),
  control_number text CHECK (length(control_number) <= 38),
  fields jsonb NOT NULL,
  original_fields jsonb,
  -- Why the line needs review before pricing (EDI-07, MOD-03), or null.
  flag jsonb,
  PRIMARY KEY (job_id, claim, line)
);

-- Claims that could not be used, by position, and why (BULK-02, EDI-07). No value from the claim is kept.
CREATE TABLE job.job_skipped (
  job_id uuid NOT NULL REFERENCES job.job ON DELETE CASCADE,
  claim int NOT NULL CHECK (claim > 0),
  position text NOT NULL CHECK (length(position) <= 100),
  reason text NOT NULL CHECK (length(reason) <= 500),
  PRIMARY KEY (job_id, claim)
);

-- What each line priced to. Written only under a current lease; a line priced twice keeps one row (BULK-10).
CREATE TABLE job.job_result (
  job_id uuid NOT NULL REFERENCES job.job ON DELETE CASCADE,
  claim int NOT NULL,
  line int NOT NULL,
  status text NOT NULL CHECK (status IN ('priced', 'provisional', 'unavailable')),
  flagged boolean NOT NULL,
  -- Whether any line of the claim is flagged, set when the claim's results are written, so a page listing flagged
  -- claims first reads only its own rows (BULK-11).
  claim_flagged boolean NOT NULL,
  reason text,
  payment_system text,
  charge_review text,
  date_basis text NOT NULL,
  -- The day a provisional estimate is priced as of; null for the requested date. Totals keep each day apart (ENG-09).
  reference_date date,
  -- The allowed amount, for totals by payment system and date basis (BULK-11); null when not known.
  allowed numeric(12, 2),
  result jsonb NOT NULL,
  PRIMARY KEY (job_id, claim, line)
);

-- Pages with flagged claims first, in the order they are read (UploadLimitTests measures a page of a job at the caps).
CREATE INDEX job_result_flagged_first ON job.job_result (job_id, (NOT claim_flagged), claim, line);

-- The autoscaler counts jobs a worker should start for (BULK-04, SCL-02): queued ones, and running ones whose lease
-- expired, to retry or to finish as failed. It reads only this view.
CREATE VIEW job.waiting AS
  SELECT count(*) AS jobs FROM job.job
  WHERE expires_at > now() AND (state = 'queued' OR (state = 'running' AND lease_expires < now()));
