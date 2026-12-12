-- Uploaded CPT descriptions are searched with CMS's (CPT-03, CODE-05): by code, exactly or by its start, and by the
-- words of a description, each through its own index (SearchPlanTests). The trigram index of migration 0010 serves
-- similar matches.
CREATE INDEX ON search.cpt_description (code text_pattern_ops);
CREATE INDEX ON search.cpt_description USING gin (to_tsvector('english', body));
