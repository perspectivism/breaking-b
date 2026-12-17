-- The Integrated Outpatient Code Editor's quarterly data files (PS-OPPS, open item 93): what the outpatient multiple
-- procedure discount needs from them (IOCE specification, section 5.3). Each table holds every version the release still
-- lists; a row applies from its first version to its last, and the version table gives each version's dates. Values are
-- kept as the files write them.
CREATE TABLE ref.ioce_version (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  version numeric NOT NULL CHECK (version = trunc(version)),
  date_started date NOT NULL,
  date_ended date NOT NULL CHECK (date_ended >= date_started),
  version_id text NOT NULL,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, version)
);

-- A code's bilateral kind, from the physician fee schedule, and whether it is a device-intensive procedure whose
-- termination takes the device offset first. 1 marks each.
CREATE TABLE ref.ioce_code (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  lo_version numeric NOT NULL CHECK (lo_version = trunc(lo_version)),
  hi_version numeric NOT NULL CHECK (hi_version >= lo_version),
  bilateral_conditional text NOT NULL CHECK (bilateral_conditional IN ('0', '1')),
  bilateral_independent text NOT NULL CHECK (bilateral_independent IN ('0', '1')),
  bilateral_inherent text NOT NULL CHECK (bilateral_inherent IN ('0', '1')),
  terminated_device text NOT NULL CHECK (terminated_device IN ('0', '1')),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code, lo_version)
);

-- Whether a modifier excludes a line from the multiple procedure discount. 1 marks it.
CREATE TABLE ref.ioce_modifier (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  modifier text NOT NULL,
  lo_version numeric NOT NULL CHECK (lo_version = trunc(lo_version)),
  hi_version numeric NOT NULL CHECK (hi_version >= lo_version),
  non_discount text NOT NULL CHECK (non_discount IN ('0', '1')),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, modifier, lo_version)
);

-- A license page can show the same text as two licenses, such as the AMA's and a dataset's own (ADR 0047): each license
-- keeps its own copy of the text, so recording one never takes the other's.
ALTER TABLE release.license_text DROP CONSTRAINT license_text_pkey, ADD PRIMARY KEY (sha256, license);
