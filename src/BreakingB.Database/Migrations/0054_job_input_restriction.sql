-- Why a line cannot be priced, as the file was read (EDI-07): an anesthesia line counted in minutes, a HIPPS rate code,
-- or days on an outpatient bill. Unlike the flag, which review checks again after each edit, it stays as read, so an
-- edit to the line or its claim never lets it be priced as one unit.
ALTER TABLE job.job_input ADD COLUMN restriction jsonb;

-- Lines read before this column existed keep the flag they were read with, while it is still theirs.
UPDATE job.job_input SET restriction = flag
WHERE flag ->> 'reason' = 'not_implemented_in_release' AND flag ->> 'text' IN (
  'The line counts anesthesia minutes, which this version does not price.',
  'The line gives a HIPPS rate code, which this version does not price.',
  'The line counts days, which this version does not price on an outpatient bill.');
