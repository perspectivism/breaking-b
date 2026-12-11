-- Physician fee schedule and anesthesia data (PS-PFS, PS-ANE). Every row names its file and record (EXP-03). A row
-- without a modifier has an empty one, because it is part of the key. Indicators are stored as published; the engine
-- reads their meanings from the relative value file's documentation (docs/payment-systems/physician-fee-schedule.md).

-- Relative values and policy indicators, with the conversion factor for clinicians who are not qualifying APM
-- participants. The OPPS values compute the imaging cap; zero where none applies.
CREATE TABLE ref.rate_pfs (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  modifier text NOT NULL,
  status text NOT NULL CHECK (status ~ '^[A-Z]$'),
  work numeric NOT NULL CHECK (work >= 0),
  pe_nonfacility numeric NOT NULL CHECK (pe_nonfacility >= 0),
  nonfacility_na text,
  pe_facility numeric NOT NULL CHECK (pe_facility >= 0),
  facility_na text,
  malpractice numeric NOT NULL CHECK (malpractice >= 0),
  pctc text NOT NULL,
  global_days text NOT NULL,
  multiple_procedure text NOT NULL,
  bilateral text NOT NULL,
  assistant text NOT NULL,
  co_surgeons text NOT NULL,
  team text NOT NULL,
  endoscopy_base text,
  imaging_family text NOT NULL,
  conversion_factor numeric NOT NULL CHECK (conversion_factor > 0),
  opps_pe_nonfacility numeric NOT NULL CHECK (opps_pe_nonfacility >= 0),
  opps_pe_facility numeric NOT NULL CHECK (opps_pe_facility >= 0),
  opps_malpractice numeric NOT NULL CHECK (opps_malpractice >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code, modifier)
);

-- For qualifying APM participants (ADJ-10): the codes their conversion factor applies to, with it. From 2026 a
-- separate file; from 2027 columns of the relative value file.
CREATE TABLE ref.rate_pfs_qp (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  modifier text NOT NULL,
  conversion_factor numeric NOT NULL CHECK (conversion_factor > 0),
  opps_pe_nonfacility numeric NOT NULL CHECK (opps_pe_nonfacility >= 0),
  opps_pe_facility numeric NOT NULL CHECK (opps_pe_facility >= 0),
  opps_malpractice numeric NOT NULL CHECK (opps_malpractice >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code, modifier)
);

-- Geographic practice cost indices by contractor and locality.
CREATE TABLE ref.pfs_gpci (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  contractor text NOT NULL,
  locality text NOT NULL,
  work numeric NOT NULL CHECK (work > 0),
  practice_expense numeric NOT NULL CHECK (practice_expense > 0),
  malpractice numeric NOT NULL CHECK (malpractice > 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, contractor, locality)
);

-- Locality anesthesia conversion factors, for clinicians who are qualifying APM participants and for those who are not.
CREATE TABLE ref.anesthesia_conversion (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  contractor text NOT NULL,
  locality text NOT NULL,
  conversion_factor numeric NOT NULL CHECK (conversion_factor > 0),
  qp_conversion_factor numeric NOT NULL CHECK (qp_conversion_factor > 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, contractor, locality)
);

-- Anesthesia base units by code. Every code is Level I, so without an accepted license the table stays empty (CPT-09).
CREATE TABLE ref.anesthesia_base_units (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  base_units numeric NOT NULL CHECK (base_units >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code)
);
