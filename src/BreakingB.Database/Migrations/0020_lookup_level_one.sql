-- A web lookup finding that is Level I content, or whose words may hold some (CPT-05, CPT-10). Such a finding is kept
-- only while the web search line of the AI use of CPT attestation stands, served only on channels that serve Level I
-- content, and deleted when an Admin removes all CPT content (CPT-06).
ALTER TABLE search.lookup_finding ADD COLUMN level_one boolean NOT NULL DEFAULT false;

-- Removing all CPT content also deletes the lookups agents asked for, which may name Level I codes (CPT-06).
GRANT DELETE ON ops.lookup_approval TO ops_writer;
