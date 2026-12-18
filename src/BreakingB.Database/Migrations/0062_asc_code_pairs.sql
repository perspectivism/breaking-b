-- The share of a surgical procedure's payment an ambulatory surgical center (ASC) loses beside each separately paid
-- pass-through device (PS-ASC, ADR 0056). CMS lists a device and a procedure with their first and last dates of service.
CREATE TABLE ref.asc_code_pair (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  device text NOT NULL,
  procedure text NOT NULL,
  share numeric NOT NULL CHECK (share BETWEEN 0 AND 1),
  effective date NOT NULL,
  last_day date NOT NULL CHECK (last_day >= effective),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, device, procedure, effective)
);
