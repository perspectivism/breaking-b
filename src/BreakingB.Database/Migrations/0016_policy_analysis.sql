-- Policy change analysis (AI-06): what Foundry found in a changed CMS document, for an Admin to review. Nothing here is
-- ever applied; a finding names a rule and a test to write, never an expected amount.
CREATE TABLE ops.policy_analysis (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  document_version_id uuid NOT NULL REFERENCES release.document_version,
  previous_version_id uuid REFERENCES release.document_version,
  created_by text NOT NULL,
  created_at timestamptz NOT NULL,
  model_version text,
  prompt_version text NOT NULL,
  passages int NOT NULL CHECK (passages >= 0),
  passages_left_out int NOT NULL CHECK (passages_left_out >= 0),
  summary text NOT NULL,
  findings jsonb NOT NULL,
  dismissed_by text,
  dismissed_at timestamptz,
  CHECK ((dismissed_by IS NULL) = (dismissed_at IS NULL))
);

GRANT SELECT ON ops.policy_analysis TO ops_reader, ops_writer, people_reader;
GRANT INSERT ON ops.policy_analysis TO ops_writer;
GRANT UPDATE (dismissed_by, dismissed_at) ON ops.policy_analysis TO ops_writer;
