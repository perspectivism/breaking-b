-- A release in use that changed far more than usual no longer asks for a decision (ADR 0072): the notices still open say so too.
UPDATE release.notice n
SET message = r.name || ' is in use, and far more of it changed than usual. Nothing is on hold: see the biggest changes on the Releases page, and roll it back only if they look wrong.'
FROM release.release r
WHERE r.id = n.release_id AND n.kind = 'findings' AND n.resolved_at IS NULL;
