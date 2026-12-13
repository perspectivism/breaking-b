-- 837I outpatient files, type of bill 13x (EDI-02), are bulk jobs of their own format. Their lines keep the setting
-- and the hospital's CCN in the job_input fields, which hold pricing inputs only (ADR 0009); the billing provider's NPI
-- the CCN is matched from is never kept.
ALTER TABLE job.job DROP CONSTRAINT job_format_check,
  ADD CONSTRAINT job_format_check CHECK (format IN ('csv', '837p', '837i'));
