-- As in 0027, and:
-- * Of two releases for the same period (year and month), the one that replaces the other ranks higher, whichever was
--   listed first, so a replacement discovered before the release it replaces still serves (ADR 0048). The rank is
--   compared only within a period: a replacement for the first quarter never outranks the second quarter's release.
-- * The parts a whole needs by a cutoff are the parts its publisher had published by then, not the parts this instance
--   had listed by then, so an instance that loads a whole after the cutoff still serves it for that cutoff (ING-19). A
--   part not yet observed, still being loaded, counts from when it was listed, so the whole waits for it.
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
           WHERE (a.dataset_id, a.part_of) = (known.dataset_id, known.part_of)
             AND coalesce(a.publisher_date, (a.first_observed_at AT TIME ZONE 'UTC')::date, (a.created_at AT TIME ZONE 'UTC')::date) <= cutoff)),
  served AS (
    SELECT complete.id, complete.dataset_id, complete.name, complete.listed, complete.service_dates,
      complete.service_dates::datemultirange - coalesce((
        SELECT range_agg(newer.service_dates) FROM complete newer
        WHERE newer.dataset_id = complete.dataset_id
          AND (newer.name = complete.name OR coalesce(newer.part_of, newer.name) IS DISTINCT FROM coalesce(complete.part_of, complete.name))
          AND (newer.stated,
               CASE WHEN (newer.year, newer.month) IS NOT DISTINCT FROM (complete.year, complete.month) THEN newer.replaces ELSE 0 END,
               newer.listed, newer.revision)
            > (complete.stated,
               CASE WHEN (newer.year, newer.month) IS NOT DISTINCT FROM (complete.year, complete.month) THEN complete.replaces ELSE 0 END,
               complete.listed, complete.revision)), '{}') AS serves
    FROM complete)
  SELECT * FROM served WHERE NOT isempty(served.serves)
$$;
