-- Releases published as several files, each a part of one whole, such as the coding edit tables (ING-20). A part
-- names its whole; the parts serve only together, once every part listed under the whole is published, so no part
-- stands in for the whole.
ALTER TABLE release.release ADD COLUMN part_of text CHECK (part_of <> '');

-- As in 0003, and: a part serves only with the rest of its whole, and the parts of one whole serve the same dates
-- side by side. A part listed only after the cutoff did not exist then.
CREATE OR REPLACE FUNCTION release.active_releases(cutoff date DEFAULT 'infinity')
RETURNS TABLE (id uuid, dataset_id text, name text, listed uuid, service_dates daterange, serves datemultirange)
LANGUAGE sql STABLE AS $$
  WITH known AS (
    SELECT r.*, original.id AS listed, original.stated_year IS NOT NULL AS stated FROM release.release r
    JOIN release.release original ON (original.dataset_id, original.name, original.revision) = (r.dataset_id, r.name, 1)
    WHERE r.status = 'published' AND coalesce(r.publisher_date, (r.first_observed_at AT TIME ZONE 'UTC')::date) <= cutoff),
  complete AS (
    SELECT known.* FROM known
    WHERE known.part_of IS NULL
      OR (SELECT count(DISTINCT k.name) FROM known k WHERE (k.dataset_id, k.part_of) = (known.dataset_id, known.part_of))
        = (SELECT count(DISTINCT a.name) FROM release.release a
           WHERE (a.dataset_id, a.part_of) = (known.dataset_id, known.part_of) AND (a.created_at AT TIME ZONE 'UTC')::date <= cutoff)),
  served AS (
    SELECT complete.id, complete.dataset_id, complete.name, complete.listed, complete.service_dates,
      complete.service_dates::datemultirange - coalesce((
        SELECT range_agg(newer.service_dates) FROM complete newer
        WHERE newer.dataset_id = complete.dataset_id
          AND (newer.name = complete.name OR coalesce(newer.part_of, newer.name) IS DISTINCT FROM coalesce(complete.part_of, complete.name))
          AND (newer.stated, newer.listed, newer.revision) > (complete.stated, complete.listed, complete.revision)), '{}') AS serves
    FROM complete)
  SELECT * FROM served WHERE NOT isempty(served.serves)
$$;
