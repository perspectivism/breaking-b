-- The fees for parenteral and enteral nutrition (PS-DME), which CMS sets by state for enteral items and nationally for
-- parenteral ones (42 CFR 414.102 and 414.105) and publishes in a file of its own, in some of a year's releases. The rural
-- amount is in base_fee where rural says so. Releases loaded before have no rows until they are read again, at the next
-- check for new files.
CREATE TABLE ref.rate_dme_nutrition (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  modifier text NOT NULL,
  modifier_2 text NOT NULL,
  state text NOT NULL CHECK (state ~ '^[A-Z]{2}$'),
  fee numeric CHECK (fee > 0),
  base_fee numeric CHECK (base_fee > 0),
  rural text NOT NULL CHECK (rural IN ('no', 'yes')),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code, modifier, modifier_2, state)
);
