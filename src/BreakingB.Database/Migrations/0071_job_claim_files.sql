-- The number of the first claim of each claim file a job was given after its first (RCN-01, ADR 0070), so a reconciliation
-- can say which file a claim is in; null for a job of one file. A payment is often checked with several, and a claim sent
-- again is in two of them.
ALTER TABLE job.job ADD COLUMN claim_files int[];
