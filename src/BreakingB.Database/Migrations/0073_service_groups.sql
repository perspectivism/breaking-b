-- CMS's groups of services, its Restructured BETOS Classification System (SRCH-01, ADR 0073): the group each code belongs to,
-- so a search for "office visit" finds the codes of "Office E&M - New". No price reads it. A Level I code is here only while
-- a CPT license is accepted, and a removal of CPT content deletes its row (CPT-06).
CREATE TABLE ref.service_group (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL,
  category text NOT NULL,
  subcategory text NOT NULL,
  family text,
  -- The words of "MRI/MRA" are two: with the slash, PostgreSQL would read a file path.
  search_words tsvector GENERATED ALWAYS AS
    (to_tsvector('english'::regconfig, translate(coalesce(family, '') || ' ' || subcategory, '/', ' '))) STORED,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL
);

CREATE INDEX ON ref.service_group (release_id);
CREATE INDEX ON ref.service_group USING gin (search_words);
