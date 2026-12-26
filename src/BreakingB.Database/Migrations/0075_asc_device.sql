-- The device's part of each surgical procedure's national rate at an ambulatory surgical center (PS-ASC): addendum FF of
-- CMS's ASC addenda. A manufacturer's credit for the device, modifiers FB and FC, takes it, or half of it, off the rate of a
-- device-intensive procedure (Medicare Claims Processing Manual, chapter 14, 40.8). Missing where CMS lists none. Releases
-- loaded before have no rows until they are read again, at the next check for new files.
CREATE TABLE ref.asc_device (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  amount numeric CHECK (amount >= 0),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id, code)
);
