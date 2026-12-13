-- A ZIP code's CBSA, for a hospital outpatient line priced without the hospital (PS-06, ADR 0041): the Census Bureau's
-- ZIP Code Tabulation Areas (ZCTAs) by county, and CMS's county to CBSA crosswalk published with each year's ASC wage index.
CREATE TABLE ref.asc_county_cbsa (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  -- State and county FIPS code; Connecticut's planning regions are listed in place of its former counties.
  fips text NOT NULL CHECK (fips ~ '^[0-9]{5}$'),
  -- The crosswalk's notes: a wage index capped at a 5 percent decline, a transition CBSA, or a state with no rural area.
  mark text NOT NULL CHECK (mark IN ('none', 'capped', 'transition', 'no_rural_area')),
  county text NOT NULL,
  state text NOT NULL CHECK (state ~ '^[A-Z]{2}$'),
  -- Five digits, or two for a state's rural areas.
  cbsa text NOT NULL CHECK (cbsa ~ '^([0-9]{2}|[0-9]{5})$'),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, fips)
);

-- A part of a county lying in no ZCTA has a row with no ZCTA; pricing leaves those out.
CREATE TABLE ref.zcta_county (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  zcta text CHECK (zcta ~ '^[0-9]{5}$'),
  county text NOT NULL CHECK (county ~ '^[0-9]{5}$'),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL
);

CREATE INDEX ON ref.zcta_county (release_id, zcta);
