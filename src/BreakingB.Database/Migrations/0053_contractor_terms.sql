-- The datasets whose own terms an Admin has accepted, as the terms read last show them (CPT-12, ADR 0050): a Medicare
-- contractor's files are used only while this lists the dataset. Pricing reads this one fact, not the acceptances.
CREATE VIEW release.accepted_terms AS
  SELECT a.license AS dataset_id FROM ops.license_acceptance a
  WHERE a.withdrawn_at IS NULL AND a.purpose = 'use' AND (a.ends_on IS NULL OR a.ends_on >= (now() AT TIME ZONE 'UTC')::date)
    AND a.text_sha256 = (
      SELECT t.sha256 FROM release.license_text t WHERE t.license = a.license ORDER BY t.last_read_at DESC, t.first_read_at DESC LIMIT 1);

-- First Coast's files were loaded before its terms had to be accepted: without an acceptance they are removed, and
-- accepting the terms then downloads them again.
INSERT INTO ops.cpt_removal (requested_by, scope, dataset)
  SELECT 'system', 'contractor', 'contractor-fees-first-coast'
  WHERE EXISTS (SELECT FROM release.release WHERE dataset_id = 'contractor-fees-first-coast')
    AND NOT EXISTS (SELECT FROM release.accepted_terms WHERE dataset_id = 'contractor-fees-first-coast');
