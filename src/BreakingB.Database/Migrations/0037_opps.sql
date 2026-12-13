-- Hospital outpatient prospective payment system (PS-OPPS, docs/payment-systems/opps.md): CMS's quarterly payment by code
-- (addendum B) and by Ambulatory Payment Classification (APC, addendum A); each final rule's ranks of comprehensive codes
-- and their complexity adjustments (addendum J), composite assignments (addendum M) and the hospitals subject to the 340B
-- remedy offset (addendum R); the rule's hospitals with the wage index it applies to each (its impact file); and the
-- outpatient Provider Specific File's latest record of each provider. A rate or copayment is missing where CMS lists
-- none; "." in a national copayment column is recorded as not applicable. Every row names its file and record (EXP-03).
CREATE TABLE ref.rate_opps (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  indicator text NOT NULL,
  apc text,
  rate numeric CHECK (rate >= 0),
  copayment numeric CHECK (copayment >= 0),
  minimum_copayment numeric CHECK (minimum_copayment >= 0),
  adjusted_copayment numeric CHECK (adjusted_copayment >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code)
);

CREATE TABLE ref.opps_apc (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  apc text NOT NULL,
  title text NOT NULL,
  indicator text NOT NULL,
  rate numeric CHECK (rate >= 0),
  copayment numeric CHECK (copayment >= 0),
  minimum_copayment numeric CHECK (minimum_copayment >= 0),
  adjusted_copayment numeric CHECK (adjusted_copayment >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, apc)
);

CREATE TABLE ref.opps_rank (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  rank numeric NOT NULL CHECK (rank >= 1),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code)
);

CREATE TABLE ref.opps_complexity (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  primary_code text NOT NULL,
  secondary_code text NOT NULL,
  apc text NOT NULL,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, primary_code, secondary_code)
);

CREATE TABLE ref.opps_composite (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  -- As written: one APC, "8005 or 8006", or "5041, 5045".
  composite text NOT NULL,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code)
);

CREATE TABLE ref.opps_remedy_offset (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  ccn text NOT NULL CHECK (ccn ~ '^[0-9A-Z]{6,10}$'),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, ccn)
);

CREATE TABLE ref.opps_hospital (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  ccn text NOT NULL CHECK (ccn ~ '^[0-9A-Z]{6,10}$'),
  name text NOT NULL,
  -- Five digits, or two for a state's rural areas.
  cbsa text NOT NULL CHECK (cbsa ~ '^([0-9]{2}|[0-9]{5})$'),
  rural_sch text NOT NULL CHECK (rural_sch IN ('Y', 'N')),
  wage_index numeric NOT NULL CHECK (wage_index > 0),
  cmhc text NOT NULL CHECK (cmhc IN ('Y', 'N')),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, ccn)
);

CREATE TABLE ref.opps_provider (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  ccn text NOT NULL CHECK (ccn ~ '^[0-9A-Z]{6,10}$'),
  -- As CMS lists it; some records have none.
  npi text,
  effective date NOT NULL,
  termination date,
  provider_type text,
  quality text,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, ccn)
);
