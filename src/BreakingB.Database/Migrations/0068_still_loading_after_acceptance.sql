-- Only an accepted license lets more of a file in, so only an acceptance since a dataset's last check makes it wait. The
-- state a check runs under also changes when a license is withdrawn or an Admin changes where CPT content is shown, which
-- bring in nothing: with those compared too, every price waited for up to an hour for files already loaded (ENG-14).
CREATE OR REPLACE VIEW release.still_loading AS
SELECT d.id AS dataset_id
FROM release.dataset d
WHERE d.loadable AND d.failed_runs = 0
  AND (SELECT s.value #>> ARRAY['datasets', d.id, 'paused'] FROM ops.setting s WHERE s.key = 'ingestion') IS DISTINCT FROM 'true'
  AND (d.checked_at IS NULL
    OR split_part(coalesce(d.checked_under, ''), '|', 1) <> concat((SELECT max(accepted_at) FROM ops.license_acceptance))
      AND ((SELECT enabled FROM release.cpt_content)
          AND EXISTS (SELECT FROM release.artifact a JOIN release.release p ON p.id = a.release_id
            WHERE p.dataset_id = d.id AND p.status = 'published' AND a.filtered_sha256 IS NOT NULL AND NOT a.level_one_published)
        OR EXISTS (SELECT FROM release.release r WHERE r.dataset_id = d.id AND r.status = 'held'
          AND (r.held_reason = 'license' OR r.held_reason = 'file' AND r.held_detail LIKE '%kept without a license%'))));
