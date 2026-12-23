-- The datasets whose files are still to be loaded (ENG-14, ADR 0065): never checked since the start, or checked before a
-- license was accepted and without what it lets in. One an Admin paused, or whose check failed, is not waited for.
-- Pricing reads it to say that a price is still loading, never that there is none. A view of the owner's, because the
-- pricing role reads no settings and no acceptances.
CREATE VIEW release.still_loading AS
SELECT d.id AS dataset_id
FROM release.dataset d
WHERE d.loadable AND d.failed_runs = 0
  AND (SELECT s.value #>> ARRAY['datasets', d.id, 'paused'] FROM ops.setting s WHERE s.key = 'ingestion') IS DISTINCT FROM 'true'
  AND (d.checked_at IS NULL
    OR d.checked_under IS DISTINCT FROM concat((SELECT max(accepted_at) FROM ops.license_acceptance), '|',
        (SELECT max(withdrawn_at) FROM ops.license_acceptance), '|', (SELECT updated_at FROM ops.setting WHERE key = 'cpt'))
      AND ((SELECT enabled FROM release.cpt_content)
          AND EXISTS (SELECT FROM release.artifact a JOIN release.release p ON p.id = a.release_id
            WHERE p.dataset_id = d.id AND p.status = 'published' AND a.filtered_sha256 IS NOT NULL AND NOT a.level_one_published)
        OR EXISTS (SELECT FROM release.release r WHERE r.dataset_id = d.id AND r.status = 'held'
          AND (r.held_reason = 'license' OR r.held_reason = 'file' AND r.held_detail LIKE '%kept without a license%'))));
