-- Which places' amounts a line's shown estimate uses: national, local or uniform (WS-01). A job's totals never add
-- national and local amounts together, as a single request's totals do not (ENG-09); null for results stored before.
ALTER TABLE job.job_result ADD COLUMN geography text CHECK (geography IN ('local', 'national', 'uniform'));
