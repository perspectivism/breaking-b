-- "(c)" also labels a clause of a license, so a year after it alone can be a changed term, not a copyright year. Only the
-- word "copyright" or its sign starts a notice now, with or without a "(c)" after it (CPT-10, ADR 0089).
CREATE OR REPLACE FUNCTION release.license_terms(body text) RETURNS text
  LANGUAGE sql IMMUTABLE PARALLEL SAFE
  RETURN regexp_replace(body, '((?:copyright|©)(?:\s|©|\(c\)|®|,)*)(?:19|20)\d\d(?:\s*(?:-|–|—|,|to)\s*(?:19|20)\d\d)*(?!\d)', '\1', 'gi');
