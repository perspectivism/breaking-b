-- Equipment amounts (PS-DME). A row without a modifier has an empty one, because it is part of the key.

-- As published: base_fee is the rural amount when rural is 'yes', and otherwise prices nothing.
CREATE TABLE ref.rate_dme (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  modifier text NOT NULL,
  modifier_2 text NOT NULL,
  state text NOT NULL CHECK (state ~ '^[A-Z]{2}$'),
  category text NOT NULL,
  fee numeric CHECK (fee > 0),
  base_fee numeric CHECK (base_fee > 0),
  rural text NOT NULL CHECK (rural IN ('no', 'yes')),
  gap_fill text NOT NULL CHECK (gap_fill IN ('no', 'yes')),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code, modifier, modifier_2, state)
);

-- In former competitive bidding areas.
CREATE TABLE ref.rate_dme_area (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  modifier text NOT NULL,
  modifier_2 text NOT NULL,
  modifier_3 text NOT NULL,
  area text NOT NULL,
  fee numeric NOT NULL CHECK (fee > 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code, modifier, modifier_2, modifier_3, area)
);

-- Diabetic testing supplies by mail, in every area.
CREATE TABLE ref.rate_dme_mail_order (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  modifier text NOT NULL,
  modifier_2 text NOT NULL,
  modifier_3 text NOT NULL,
  fee numeric NOT NULL CHECK (fee > 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code, modifier, modifier_2, modifier_3)
);
