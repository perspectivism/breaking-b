-- Claims skipped because another insurer pays them, which need no correction, are counted apart from those that do (EDI-02).
ALTER TABLE job.job ADD COLUMN claims_other_insurer int NOT NULL DEFAULT 0 CHECK (claims_other_insurer >= 0);
ALTER TABLE job.job_skipped ADD COLUMN other_insurer boolean NOT NULL DEFAULT false;

-- The earlier claims of a page's patients and billing providers (EDI-14) are found by this. By the primary key alone, each
-- claim of the page read every claim of the job whenever the table's statistics did not know the job yet.
CREATE INDEX job_claim_links ON job.job_claim (job_id, patient, provider, claim);
