-- A finding whose source's recorded terms do not permit storing it serves only the lookup that found it: never reused,
-- and deleted when it expires (AI-16, ING-20, ADR 0051).
ALTER TABLE search.lookup_finding ADD COLUMN lookup_only boolean NOT NULL DEFAULT false;
ALTER TABLE search.lookup_finding ADD CONSTRAINT lookup_finding_lookup_only CHECK (NOT (lookup_only AND shared));

-- Findings kept before were checked against words anywhere on their page, not beside the amount or the code (AI-04), so
-- none can be trusted as verified: they go, and the next lookup checks the page again.
DELETE FROM search.lookup_finding;

CREATE INDEX lookup_finding_lookup_only ON search.lookup_finding (expires_at) WHERE lookup_only;
