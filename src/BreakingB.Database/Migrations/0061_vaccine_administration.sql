-- What Medicare pays for giving an influenza, pneumococcal, hepatitis B or COVID-19 vaccine, and the additional payment for
-- giving one at home, by locality (PS-VAX, ADR 0055). Two datasets fill it: the COVID-19 file names a Level I code.
CREATE TABLE ref.rate_vaccine_administration (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  contractor text NOT NULL,
  locality text NOT NULL,
  code text NOT NULL,
  gaf numeric NOT NULL CHECK (gaf > 0),
  rate numeric NOT NULL CHECK (rate >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, contractor, locality, code)
);
