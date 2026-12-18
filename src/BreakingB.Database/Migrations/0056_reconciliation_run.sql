-- Deleting a reconciliation ends every hold on it (BULK-10). Each reconciliation gets an identifier of its own, so a
-- worker's lease on a deleted one never matches the one created after it, whose lease numbers start again.
ALTER TABLE job.reconciliation ADD COLUMN run uuid NOT NULL DEFAULT uuidv7();

-- Remittance file numbers are never used twice in a job, so a reader still reading a deleted file never writes into a
-- file attached after it: how many files the job has started, deleted or not.
ALTER TABLE job.job ADD COLUMN remittance_files_started int NOT NULL DEFAULT 0 CHECK (remittance_files_started >= 0);
UPDATE job.job j SET remittance_files_started = f.files
FROM (SELECT job_id, max(file) AS files FROM job.remittance_file GROUP BY job_id) f WHERE f.job_id = j.id;
