-- Amounts a document sets for one year (ADJ-06, PS-CLFS, ADR 0078): the Part B deductible from its Federal Register notice, and
-- the laboratory travel allowance's rate per mile from CMS's transmittal, under the names data/rules/policy.json gives them.
-- The rate per mile is the sum of the two parts, which only the check of the document reads.
CREATE TABLE ref.yearly_value (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  name text NOT NULL,
  amount numeric NOT NULL CHECK (amount > 0),
  mileage numeric CHECK (mileage > 0),
  personnel numeric CHECK (personnel > 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL
);

CREATE INDEX ON ref.yearly_value (release_id);
