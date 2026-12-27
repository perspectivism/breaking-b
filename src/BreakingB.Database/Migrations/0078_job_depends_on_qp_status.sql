-- Whether any line of a priced job has an amount that depends on qp_status (ADJ-10), so that a job where none does, such as
-- one of equipment, does not ask. Null until the job has a price, and for a job priced before this column.
ALTER TABLE job.job ADD COLUMN depends_on_qp_status boolean;
