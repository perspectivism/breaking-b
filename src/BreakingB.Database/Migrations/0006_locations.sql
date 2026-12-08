-- What else a ZIP code decides. A ZIP code counts as text of five characters, so one that lost its
-- leading zero is refused.

CREATE TABLE ref.dmepos_area_zip (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  state text NOT NULL CHECK (state ~ '^[A-Z]{2}$'),
  zip text NOT NULL CHECK (length(zip) = 5),
  area text NOT NULL,
  area_name text NOT NULL,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, zip)
);

CREATE TABLE ref.dmepos_rural_zip (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  state text NOT NULL CHECK (state ~ '^[A-Z]{2}$'),
  zip text NOT NULL CHECK (length(zip) = 5),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, zip)
);

-- Which bonus a ZIP code earns is its release's dataset: primary care or mental health.
CREATE TABLE ref.hpsa_zip (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  state text NOT NULL CHECK (state ~ '^[A-Z]{2}$'),
  zip text NOT NULL CHECK (length(zip) = 5),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, zip)
);

-- Over a million rows in a release.
CREATE TABLE ref.zip_plus_four (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  state text NOT NULL CHECK (state ~ '^[A-Z]{2}$'),
  zip text NOT NULL CHECK (length(zip) = 5),
  plus_four text NOT NULL CHECK (plus_four ~ '^[0-9]{4}$'),
  contractor text NOT NULL,
  locality text NOT NULL,
  area text NOT NULL CHECK (area IN ('rural', 'super_rural', 'urban')),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, zip, plus_four)
);
