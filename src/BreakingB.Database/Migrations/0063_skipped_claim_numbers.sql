-- A skipped 837 claim keeps its control number, treated as PHI (BULK-05, ADR 0009), so a remittance that answers it
-- says so and a priced claim sharing the number is never matched as certain (RCN-02). It is used only for matching:
-- the skipped-claims list, its CSV and the API do not return it. A skipped CSV claim keeps none.
ALTER TABLE job.job_skipped ADD COLUMN control_number text CHECK (length(control_number) <= 38);
