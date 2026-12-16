-- The license checklist (ADR 0047): besides the AMA license CMS shows (CPT-04), an Admin accepts the ADA notice for
-- dental codes (CPT-11) and a Medicare contractor's terms as the license for the Level I rows of its files (CPT-12).
-- Each text and each acceptance names its license: ama, ada, or the contractor dataset whose terms it is. Rows from
-- before this migration are the AMA license's.
ALTER TABLE release.license_text
  ADD COLUMN license text NOT NULL DEFAULT 'ama' CHECK (license ~ '^[a-z0-9][a-z0-9-]{1,63}$');

ALTER TABLE ops.license_acceptance
  ADD COLUMN license text NOT NULL DEFAULT 'ama' CHECK (license ~ '^[a-z0-9][a-z0-9-]{1,63}$'),
  DROP CONSTRAINT license_acceptance_purpose_check,
  ADD CONSTRAINT license_acceptance_purpose_check CHECK (purpose IN ('download', 'upload', 'use')),
  -- Only the AMA license has a mode; the others are accepted for use.
  ADD CONSTRAINT license_acceptance_purpose_of_license CHECK ((license = 'ama') = (purpose IN ('download', 'upload')));

-- At most one acceptance holds for each license but the AMA's, whose acceptances the CPT content rules keep (CPT-04);
-- accepting again withdraws the one before.
CREATE UNIQUE INDEX license_acceptance_one_held ON ops.license_acceptance (license) WHERE withdrawn_at IS NULL AND license <> 'ama';

-- A request about licensed content, which the ingest job carries out within a minute, as the autoscaler counts these
-- requests (Queues.WaitingRequests): remove all CPT content (CPT-06); remove dental content when the ADA notice is
-- withdrawn (CPT-11); remove a contractor's Level I rows when its terms are withdrawn (CPT-12); or check again the
-- datasets a newly accepted license changes (CPT-04).
ALTER TABLE ops.cpt_removal
  ADD COLUMN scope text NOT NULL DEFAULT 'cpt' CHECK (scope IN ('cpt', 'dental', 'contractor', 'licenses')),
  ADD COLUMN dataset text CHECK ((scope = 'contractor') = (dataset IS NOT NULL));

-- Whether this instance keeps dental codes (CPT-11): an Admin confirmed the ADA notice this version shows, and it has
-- not ended. Pricing, search, AI features and ingestion all read this one fact. The checksum is DentalNotice.Sha256:
-- a changed notice needs a migration that redefines this view with its checksum and asks for a dental removal, and a
-- test fails until one does.
CREATE VIEW release.dental_content AS
  SELECT EXISTS (
    SELECT FROM ops.license_acceptance
    WHERE license = 'ada' AND text_sha256 = 'c93324be046a37ea43e658fa1d77a3030115919598f1d21dd346472e07ff5b40'
      AND withdrawn_at IS NULL AND (ends_on IS NULL OR ends_on >= (now() AT TIME ZONE 'UTC')::date)
  ) AS enabled;

-- The descriptions of dental codes as CMS's relative value file writes them (CPT-11), loaded only while the ADA notice
-- is accepted, for search, display and AI explanations.
CREATE TABLE ref.dental_description (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL CHECK (code ~ '^D[0-9]{4}$'),
  modifier text NOT NULL,
  description text,
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL
);

CREATE INDEX ON ref.dental_description (release_id);
CREATE INDEX ON ref.dental_description (code);

-- Dental rows of a downloaded file (CPT-11): how many it has, counted whenever all of them are read (null until then);
-- whether its filtered copy keeps them; and whether the rows published from it do. Accepting or withdrawing the ADA
-- license loads again the files with dental rows, or not yet counted, whose published rows do not match.
ALTER TABLE release.artifact
  ADD COLUMN dental_rows int CHECK (dental_rows >= 0),
  ADD COLUMN filtered_dental boolean NOT NULL DEFAULT false,
  ADD COLUMN dental_published boolean NOT NULL DEFAULT false,
  -- Archived only as published, under a license, because it could not be filtered: never served, and a removal of
  -- the content its license covered deletes it (CPT-06, CPT-12).
  ADD COLUMN unfiltered_licensed boolean NOT NULL DEFAULT false;

-- Files loaded before this migration kept their dental rows, with no license to cover them: their filtered copies
-- may hold some, and the reference tables do. A dental removal deletes both; a published release whose copy it deletes
-- is downloaded again at the next check while its publisher still lists it.
UPDATE release.artifact SET filtered_dental = true WHERE filtered_sha256 IS NOT NULL;

INSERT INTO ops.cpt_removal (requested_by, scope)
  SELECT 'system', 'dental' WHERE EXISTS (SELECT FROM release.artifact);
