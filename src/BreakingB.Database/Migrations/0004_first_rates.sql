-- The first reference data: drugs, ambulance and ZIP codes. Every row names its file and record
-- (EXP-03). A missing amount is NULL; not_applicable lists the fields the file marks so (ING-05).

-- Drugs Part B does not pay for, because their manufacturers have no rebate agreement.
CREATE TABLE ref.drug_not_payable (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  level_one boolean NOT NULL GENERATED ALWAYS AS (code ~ '^[0-9]') STORED,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code)
);

CREATE TABLE ref.rate_ambulance (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  contractor text NOT NULL,
  locality text NOT NULL,
  code text NOT NULL,
  relative_value numeric NOT NULL,
  practice_cost_index numeric NOT NULL,
  base_rate numeric NOT NULL CHECK (base_rate >= 0),
  urban numeric CHECK (urban >= 0),
  rural numeric CHECK (rural >= 0),
  super_rural numeric CHECK (super_rural >= 0),
  rural_miles_1_to_17 numeric CHECK (rural_miles_1_to_17 >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  EXCLUDE USING gist (release_id WITH =, code WITH =, contractor WITH =, locality WITH =, service_dates WITH &&)
);

CREATE TABLE ref.rate_drug (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  level_one boolean NOT NULL GENERATED ALWAYS AS (code ~ '^[0-9]') STORED,
  dosage text,
  payment_limit numeric CHECK (payment_limit > 0),
  coinsurance_percent numeric CHECK (coinsurance_percent BETWEEN 0 AND 100),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  EXCLUDE USING gist (release_id WITH =, code WITH =, service_dates WITH &&)
);

CREATE TABLE ref.zip_locality (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  zip text NOT NULL,
  state text NOT NULL CHECK (state ~ '^[A-Z]{2}$'),
  contractor text NOT NULL,
  locality text NOT NULL,
  area text NOT NULL CHECK (area IN ('rural', 'super_rural', 'urban')),
  extension text NOT NULL CHECK (extension IN ('unused', 'used')),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  EXCLUDE USING gist (release_id WITH =, zip WITH =, service_dates WITH &&)
);
