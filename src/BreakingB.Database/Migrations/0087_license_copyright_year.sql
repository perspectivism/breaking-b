-- A license text that changed only the years of its copyright notice states the same terms, so an acceptance of it goes
-- on (CPT-10, ADR 0089). CMS's license page for CPT changes that year every January. Any other changed word is a new
-- text, which an Admin reads and accepts.

-- The text without the years that follow a copyright sign or the word "copyright", such as "1995 - 2026".
CREATE FUNCTION release.license_terms(body text) RETURNS text
  LANGUAGE sql IMMUTABLE PARALLEL SAFE
  RETURN regexp_replace(body, '((?:copyright|©|\(c\))(?:\s|©|\(c\)|®|,)*)(?:19|20)\d\d(?:\s*(?:-|–|—|,|to)\s*(?:19|20)\d\d)*(?!\d)', '\1', 'gi');

-- Whether two texts of one license state the same terms: the same text, or two kept ones that differ only in those years.
CREATE FUNCTION release.same_terms(of_license text, accepted text, shown text) RETURNS boolean
  LANGUAGE sql STABLE PARALLEL SAFE
  RETURN accepted = shown OR EXISTS (
    SELECT FROM release.license_text a JOIN release.license_text s ON release.license_terms(s.body) = release.license_terms(a.body)
    WHERE a.license = of_license AND a.sha256 = accepted AND s.license = of_license AND s.sha256 = shown);

CREATE OR REPLACE VIEW release.accepted_terms AS
  SELECT a.license AS dataset_id FROM ops.license_acceptance a
  WHERE a.withdrawn_at IS NULL AND a.purpose = 'use' AND (a.ends_on IS NULL OR a.ends_on >= (now() AT TIME ZONE 'UTC')::date)
    AND release.same_terms(a.license, a.text_sha256, (
      SELECT t.sha256 FROM release.license_text t WHERE t.license = a.license ORDER BY t.last_read_at DESC, t.first_read_at DESC LIMIT 1));
