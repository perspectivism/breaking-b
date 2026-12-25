-- What a payment reconciliation adds up and sorts by (RCN-05, ADR 0069): each line's code and date as priced, or as paid; and for a
-- line paid less or more than estimated or denied, its differences, reported less estimated, against the estimate closest
-- to what was reported, and its charge.
ALTER TABLE job.reconciliation_line
  ADD COLUMN code text,
  ADD COLUMN service_date date,
  ADD COLUMN payment_difference numeric,
  ADD COLUMN allowed_difference numeric,
  ADD COLUMN charge numeric;

-- One code's lines, a page at a time.
CREATE INDEX reconciliation_line_code ON job.reconciliation_line (job_id, code, row_number);

-- Reports made before are made again, so each has its totals, its denied lines apart and its largest differences first.
DELETE FROM job.reconciliation_line WHERE job_id IN (SELECT job_id FROM job.reconciliation WHERE state = 'complete');
UPDATE job.reconciliation SET state = 'queued', queued_at = now(), started_at = NULL, finished_at = NULL, attempts = 0,
  lease_number = lease_number + 1, lease_expires = NULL
WHERE state = 'complete';
