-- CMS's Medicare provider taxonomy crosswalk (EDI-01, ADR 0043): the taxonomy codes that go with each Medicare specialty
-- code, so a bulk job reads an 837P rendering provider's taxonomy as the provider type. Values are kept as the file
-- writes them; pricing trims the taxonomy and reads the specialty code's first two characters, before any footnote mark.
CREATE TABLE ref.provider_taxonomy (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  specialty text,
  provider_type text,
  taxonomy text,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL
);

CREATE INDEX ON ref.provider_taxonomy (release_id);
