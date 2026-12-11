-- Code and description search (SRCH-01, SCL-10). Each search runs one index lookup per kind of match: the code, the
-- start of the code, the words of the descriptions, and similar words. Without these, every search read and stemmed
-- each code of the release, and the load test failed its search target (docs/architecture/scaling.md#load-test-results).
-- Modifiers are a few hundred rows, so they share the column but need no index.
--
-- Locks: adding a stored generated column rewrites each table under an ACCESS EXCLUSIVE lock, and CREATE INDEX blocks
-- writes, so while this migration runs, searches from the running release wait and loads into these tables wait. The
-- time grows with the number of codes across all releases; run it during a quiet period on a large database.

ALTER TABLE ref.hcpcs_code ADD COLUMN search_words tsvector GENERATED ALWAYS AS
  (to_tsvector('english'::regconfig, coalesce(long_description, '') || ' ' || coalesce(short_description, ''))) STORED;
ALTER TABLE ref.hcpcs_modifier ADD COLUMN search_words tsvector GENERATED ALWAYS AS
  (to_tsvector('english'::regconfig, coalesce(long_description, '') || ' ' || coalesce(short_description, ''))) STORED;

CREATE INDEX hcpcs_code_code_pattern ON ref.hcpcs_code (code text_pattern_ops);
CREATE INDEX hcpcs_code_search_words ON ref.hcpcs_code USING gin (search_words);
CREATE INDEX hcpcs_code_similar_words ON ref.hcpcs_code USING gin ((coalesce(long_description, short_description, '')) gin_trgm_ops);
