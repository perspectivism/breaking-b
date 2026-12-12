-- Which claims of an 837P file are for the same patient and billing provider (EDI-14), so a rule whose scope spans
-- claims sees the earlier claims' lines. Intake matches the identifiers in memory and keeps only numbers that count from
-- 1 within the job, never the identifiers (ADR 0009).
ALTER TABLE job.job_claim
  ADD COLUMN patient int CHECK (patient > 0),
  ADD COLUMN provider int CHECK (provider > 0),
  -- Other claims in the file could not be matched reliably to this one: reported where it matters.
  ADD COLUMN unlinked boolean NOT NULL DEFAULT false;
