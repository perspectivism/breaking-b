-- The provider taxonomy codes in CMS's crosswalk are NUCC's code set (EDI-01, ADR 0047): the crosswalk is downloaded,
-- loaded and read only while an Admin confirms Breaking B's NUCC notice on the license checklist.

-- Whether this instance uses the taxonomy codes: an Admin confirmed the NUCC notice this version shows, and it has not
-- ended. Pricing and ingestion read this one fact. The checksum is TaxonomyNotice.Sha256: a changed notice needs a
-- migration that redefines this view with its checksum and asks for a taxonomy removal, and a test fails until one does.
CREATE VIEW release.taxonomy_content AS
  SELECT EXISTS (
    SELECT FROM ops.license_acceptance
    WHERE license = 'nucc' AND text_sha256 = 'c5a4d78bf2e00b9d7905d78c3af7e664993159bc30478d4ee337805cd69f13d2'
      AND withdrawn_at IS NULL AND (ends_on IS NULL OR ends_on >= (now() AT TIME ZONE 'UTC')::date)
  ) AS enabled;

-- A taxonomy removal deletes the loaded crosswalk and its archived files once the NUCC notice is withdrawn.
ALTER TABLE ops.cpt_removal
  DROP CONSTRAINT cpt_removal_scope_check,
  ADD CONSTRAINT cpt_removal_scope_check CHECK (scope IN ('cpt', 'dental', 'contractor', 'licenses', 'taxonomy'));

-- A crosswalk loaded before this migration had no confirmation to cover it: it is removed until an Admin confirms the
-- notice, and accepting it then downloads the crosswalk again.
INSERT INTO ops.cpt_removal (requested_by, scope)
  SELECT 'system', 'taxonomy' WHERE EXISTS (SELECT FROM release.release WHERE dataset_id = 'provider-taxonomy');
