-- National Correct Coding Initiative (NCCI) edits (ENG-10): medically unlikely edits (MUEs), procedure-to-procedure (PTP)
-- edits and add-on code edits, stored as CMS publishes them. Every row names its file and record (EXP-03). Each table
-- has one dataset per setting; the release says which.

-- An MUE: the most units of the code one provider reports for one beneficiary, per line (indicator 1) or per date of
-- service (2: policy, 3: clinical). A code with no row has no published MUE; CMS keeps some confidential.
CREATE TABLE ref.edit_mue (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  units numeric NOT NULL CHECK (units >= 0 AND units = trunc(units)),
  indicator text NOT NULL CHECK (indicator IN ('1', '2', '3')),
  rationale text NOT NULL,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code)
);

-- A PTP edit: the column two code is not paid with the column one code from effective up to deletion (none: still in
-- effect). The modifier indicator says whether an NCCI-associated modifier lets both be paid: 0 never, 1 with one, 9
-- not applicable. A pair can be listed more than once, so every value is part of the key.
CREATE TABLE ref.edit_ptp (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  column_one text NOT NULL,
  column_two text NOT NULL,
  effective date NOT NULL,
  deletion date CHECK (deletion >= effective),
  modifier_indicator text NOT NULL CHECK (modifier_indicator IN ('0', '1', '9')),
  rationale text NOT NULL,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL
);

-- Pricing reads a release's rows together, and a person looks a pair up.
CREATE INDEX ON ref.edit_ptp (release_id, column_one, column_two);

-- An add-on code edit: the add-on code is paid only with a primary code. Type 1 lists its primary codes; for types 2
-- and 3 the contractor decides, and a missing primary code (CMS writes CCCCC, stored as not applicable) means the
-- contractor defines them.
CREATE TABLE ref.edit_add_on (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  type text NOT NULL CHECK (type IN ('1', '2', '3')),
  add_on text NOT NULL,
  add_on_deletion date,
  primary_code text,
  primary_deletion date,
  effective date NOT NULL,
  deletion date,
  notes text,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  UNIQUE NULLS NOT DISTINCT (release_id, add_on, primary_code, effective)
);
