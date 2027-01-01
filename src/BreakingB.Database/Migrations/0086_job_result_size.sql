-- A summary, a filtered page and every download of a job of about 25,000 lines took longer than the 30 seconds a request
-- may: each read every line's stored result, steps included, to find the Level I lines that exports leave out (BULK-11,
-- CPT-10). Now each row says whether its line has Level I content, its steps are kept apart and read only when asked
-- for, and a finished job's counts are kept once counted.
--
-- Locks: a job being priced or read waits while its results are written again; they are kept 24 hours by default.
ALTER TABLE job.job_result
  -- From the stored result itself, so no writer can leave it out.
  ADD COLUMN level_one boolean NOT NULL GENERATED ALWAYS AS (
    coalesce(result->'input'->>'code' ~ '^[0-9].{4}$', false)
    OR jsonb_path_exists(result, '$.input.modifiers[*] ? (@ like_regex "^[0-9].$")')) STORED,
  -- The steps of each estimate, as JSON; null for a line without any, and for one priced before, whose result holds them.
  ADD COLUMN traces text COMPRESSION lz4;

-- The same for the rows of a payment reconciliation, which its totals and filters read.
ALTER TABLE job.reconciliation_line
  ADD COLUMN level_one boolean NOT NULL GENERATED ALWAYS AS (
    kind = 'matched' AND (coalesce(result->'priced'->>'code' ~ '^[0-9].{4}$', false)
      OR jsonb_path_exists(result, '$.priced.modifiers[*] ? (@ like_regex "^[0-9].$")'))) STORED;

-- A remittance claim that could not be used keeps its control number where that could be read, so the claim it answers
-- says so instead of reading as unanswered (RCN-02, ADR 0009).
ALTER TABLE job.remittance_claim DROP CONSTRAINT remittance_claim_check1;
ALTER TABLE job.remittance_claim ADD CHECK (fields IS NULL OR control_number IS NOT NULL);

-- The lines of a complete job counted by everything its summary groups them by, with Level I lines served or left out.
-- Written when the job completes or is first asked for; deleted with its results.
CREATE TABLE job.job_tally (
  job_id uuid NOT NULL REFERENCES job.job ON DELETE CASCADE,
  level_one boolean NOT NULL,
  tally jsonb NOT NULL,
  PRIMARY KEY (job_id, level_one)
);
