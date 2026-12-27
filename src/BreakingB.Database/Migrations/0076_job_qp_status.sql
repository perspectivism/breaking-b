-- Whether the clinicians of a job's claims are qualifying Alternative Payment Model participants (ADJ-10), which no claim or
-- payment file says: chosen once for the job, and null while it is not known.
ALTER TABLE job.job ADD COLUMN qp_status text CHECK (qp_status IN ('qp', 'notQp'));
