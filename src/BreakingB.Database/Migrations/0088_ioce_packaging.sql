-- What the outpatient code editor's packaging decisions need from its data files (PS-OPPS, open item 77; IOCE
-- specification, sections 5.3 to 5.6 and 5.11). 1 marks a code on each list. Releases loaded before stay without them
-- until they are read again, at the next check for new files.
ALTER TABLE ref.ioce_code
  ADD COLUMN addon_software text CHECK (addon_software IN ('0', '1')),
  ADD COLUMN advance_care_planning text CHECK (advance_care_planning IN ('0', '1')),
  ADD COLUMN annual_wellness_visit text CHECK (annual_wellness_visit IN ('0', '1')),
  ADD COLUMN comprehensive_exclusion text CHECK (comprehensive_exclusion IN ('0', '1')),
  ADD COLUMN critical_care_ancillary text CHECK (critical_care_ancillary IN ('0', '1')),
  ADD COLUMN radiosurgery_planning text CHECK (radiosurgery_planning IN ('0', '1')),
  ADD COLUMN separate_procedure text CHECK (separate_procedure IN ('0', '1')),
  ADD COLUMN stv_packaged text CHECK (stv_packaged IN ('0', '1')),
  ADD COLUMN therapy_conditional text CHECK (therapy_conditional IN ('0', '1'));

-- The primary procedures of a software add-on code, without one of which the editor denies it (edit 106).
CREATE TABLE ref.ioce_addon_software (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  add_on text NOT NULL,
  primary_code text NOT NULL,
  lo_version numeric NOT NULL CHECK (lo_version = trunc(lo_version)),
  hi_version numeric NOT NULL CHECK (hi_version >= lo_version),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, add_on, primary_code, lo_version)
);

-- A comprehensive procedure's rank for choosing the primary one on a claim: 1 is chosen first (section 5.6.3).
CREATE TABLE ref.ioce_comprehensive (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  lo_version numeric NOT NULL CHECK (lo_version = trunc(lo_version)),
  hi_version numeric NOT NULL CHECK (hi_version >= lo_version),
  rank numeric NOT NULL CHECK (rank > 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code, lo_version)
);

-- What a device-intensive procedure's rate includes for its device, in cents as the file writes it:
-- taken off before the discount when the procedure is discontinued before anesthesia.
CREATE TABLE ref.ioce_device_offset (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  lo_version numeric NOT NULL CHECK (lo_version = trunc(lo_version)),
  hi_version numeric NOT NULL CHECK (hi_version >= lo_version),
  offset_amount numeric NOT NULL CHECK (offset_amount >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code, lo_version)
);
