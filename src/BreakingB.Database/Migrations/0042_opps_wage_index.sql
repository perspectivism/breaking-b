-- What CMS's OPPS Pricer works a hospital's wage index out from when CMS's OPPS impact file does not list the hospital,
-- such as a children's or cancer hospital (PS-06, ADR 0044): the outpatient Provider Specific File's wage index fields
-- (Medicare Claims Processing Manual, chapter 4, section 50.1); each inpatient final rule's wage index by CBSA and state
-- (its table 3) and out-migration adjustment by county (its table 4A); and CMS's list of enrolled hospitals, which names
-- them. Values are kept as the files write them. Every row names its file and record (EXP-03).
ALTER TABLE ref.opps_provider
  ADD COLUMN waiver text,
  ADD COLUMN special_payment text,
  ADD COLUMN cbsa_actual text,
  ADD COLUMN cbsa_wage text,
  ADD COLUMN payment_cbsa text,
  ADD COLUMN special_wage_index numeric,
  ADD COLUMN state_code text,
  ADD COLUMN county_code text,
  ADD COLUMN supplemental_flag text,
  ADD COLUMN supplemental_wage_index numeric;

CREATE TABLE ref.ipps_wage_index (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  -- Five digits, or a state's two-digit code for its rural areas.
  cbsa text NOT NULL,
  state_code text NOT NULL,
  wage_index numeric CHECK (wage_index > 0),
  reclassified numeric CHECK (reclassified > 0),
  imputed_floor numeric CHECK (imputed_floor > 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, cbsa, state_code)
);

CREATE TABLE ref.ipps_outmigration (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  county text NOT NULL,
  adjustment numeric NOT NULL CHECK (adjustment >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, county)
);

CREATE TABLE ref.hospital_enrollment (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  enrollment text NOT NULL,
  ccn text,
  name text NOT NULL,
  dba text,
  provider_type text NOT NULL,
  state text,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, enrollment)
);
