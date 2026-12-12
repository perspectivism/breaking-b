-- A Medicare contractor's own fees for the codes CMS leaves to it (PS-09, PS-03): one row for each contractor,
-- locality, code, modifier and note, where the note "facility" marks the amounts for a facility setting and "opps_cap"
-- a technical component capped at the OPPS amount (docs/payment-systems/contractor-fees.md). A row without a modifier
-- has an empty one, because it is part of the key. Every row names its file and record (EXP-03).
CREATE TABLE ref.rate_contractor (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  contractor text NOT NULL,
  locality text NOT NULL,
  code text NOT NULL,
  modifier text NOT NULL,
  note text NOT NULL CHECK (note IN ('none', 'facility', 'opps_cap')),
  par numeric NOT NULL CHECK (par >= 0),
  nonpar numeric NOT NULL CHECK (nonpar >= 0),
  limiting_charge numeric NOT NULL CHECK (limiting_charge >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, contractor, locality, code, modifier, note)
);

-- One amount for the facility setting and one for every other at most: a row noted opps_cap is not a third.
CREATE UNIQUE INDEX rate_contractor_setting ON ref.rate_contractor (release_id, contractor, locality, code, modifier, (note = 'facility'));
