-- The inputs CMS published beside each locality anesthesia conversion factor, so that validation can recompute the
-- factors (ING-05). Releases loaded before stay without them.
ALTER TABLE ref.anesthesia_conversion
  ADD COLUMN work_gpci numeric CHECK (work_gpci > 0),
  ADD COLUMN pe_gpci numeric CHECK (pe_gpci > 0),
  ADD COLUMN mp_gpci numeric CHECK (mp_gpci > 0);

-- The work, practice expense and malpractice shares of a year's anesthesia factors, from the file's second sheet where
-- CMS publishes it as its own file. Validation only; no price reads them.
CREATE TABLE ref.anesthesia_share (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  work numeric NOT NULL CHECK (work > 0 AND work < 1),
  pe numeric NOT NULL CHECK (pe > 0 AND pe < 1),
  mp numeric NOT NULL CHECK (mp > 0 AND mp < 1),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  PRIMARY KEY (release_id)
);
