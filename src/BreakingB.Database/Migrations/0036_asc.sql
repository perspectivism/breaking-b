-- Ambulatory surgical center (ASC) payment (PS-ASC, docs/payment-systems/asc.md): CMS's covered surgical procedures
-- (addendum AA) and covered ancillary services (addendum BB) with their payment indicators and national unadjusted
-- rates, and the wage index by core-based statistical area (CBSA) for ASCs. A rate is missing where the indicator pays
-- nothing separately. Marks are CMS's asterisks beside a code: none, office_based_temporary, preventive or non_opioid.
-- Every row names its file and record (EXP-03).
CREATE TABLE ref.rate_asc_surgical (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  marks text NOT NULL CHECK (marks IN ('none', 'office_based_temporary', 'preventive', 'non_opioid')),
  discounted text NOT NULL CHECK (discounted IN ('Y', 'N')),
  indicator text NOT NULL,
  rate numeric CHECK (rate >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code)
);

CREATE TABLE ref.rate_asc_ancillary (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  marks text NOT NULL CHECK (marks IN ('none', 'office_based_temporary', 'preventive', 'non_opioid')),
  indicator text NOT NULL,
  rate numeric CHECK (rate >= 0),
  ira_copayment numeric CHECK (ira_copayment >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code)
);

CREATE TABLE ref.asc_wage_index (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  -- Five digits, or two for a state's rural areas: a dropped leading zero would never match a request.
  cbsa text NOT NULL CHECK (cbsa ~ '^([0-9]{2}|[0-9]{5})$'),
  name text NOT NULL,
  -- Zero where a state has no rural area, as the 2026 file lists New Jersey and Rhode Island.
  wage_index numeric NOT NULL CHECK (wage_index >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, cbsa)
);
