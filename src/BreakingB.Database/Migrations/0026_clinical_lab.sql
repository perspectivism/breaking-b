-- Clinical laboratory fee schedule (PS-CLFS). Every row names its file and record (EXP-03). A row without a modifier
-- has an empty one, because it is part of the key. The indicator is stored as published: N for a national rate, L for
-- a test the contractor prices, with a rate of zero (docs/payment-systems/clinical-lab.md).
CREATE TABLE ref.rate_clfs (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  modifier text NOT NULL,
  effective date NOT NULL,
  indicator text NOT NULL CHECK (indicator IN ('L', 'N')),
  rate numeric NOT NULL CHECK (rate >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code, modifier)
);
