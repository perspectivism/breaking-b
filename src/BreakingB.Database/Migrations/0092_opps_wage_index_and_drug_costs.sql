-- CMS's yearly OPPS file of each hospital's wage index the year before, which the cap on a decrease works from, and of the
-- special wage indexes of the transitional exception (PS-06, ADR 0090). They stand in for a hospital's Provider Specific
-- File record until the one for the year is out.
CREATE TABLE ref.opps_prior_wage_index (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  ccn text NOT NULL,
  wage_index numeric NOT NULL CHECK (wage_index > 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, ccn)
);

CREATE TABLE ref.opps_special_wage_index (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  ccn text NOT NULL,
  wage_index numeric NOT NULL CHECK (wage_index > 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, ccn)
);

-- Hospitals' average cost of a unit of each drug, from each OPPS final rule's cost statistics (PS-OPPS, ADR 0053): a rate
-- equal to it is not lowered under the 340B program. claims_code is the code of the claims year; code, the payment year's.
CREATE TABLE ref.opps_drug_cost (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  claims_code text NOT NULL,
  code text,
  mean_unit_cost numeric CHECK (mean_unit_cost >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, claims_code)
);
