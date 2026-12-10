-- The AI usage ledger (AI-08, ADM-11): one row for every attempt sent to Foundry, with the usage Foundry reported.
-- Never the prompt, the reply, the caller or anything from uploads; only what was used and how it ended.
CREATE TABLE ops.ai_usage (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  started_at timestamptz NOT NULL,
  -- The daily window the attempt belongs to: the Coordinated Universal Time (UTC) day it started.
  window_day date NOT NULL,
  feature text NOT NULL CHECK (feature ~ '^[a-z_]{1,40}$'),
  role text NOT NULL CHECK (role IN ('embeddings', 'explanations', 'proposals')),
  deployment text NOT NULL CHECK (length(deployment) BETWEEN 1 AND 200),
  -- The model and version Foundry says answered, once it has.
  model_version text CHECK (length(model_version) <= 200),
  prompt_version text NOT NULL CHECK (length(prompt_version) BETWEEN 1 AND 40),
  -- pending until the reply; unknown when it never came, so its usage is not known to be zero.
  outcome text NOT NULL CHECK (outcome IN ('pending', 'ok', 'refused', 'throttled', 'failed', 'unknown')),
  input_tokens int CHECK (input_tokens >= 0),
  output_tokens int CHECK (output_tokens >= 0),
  billable_searches int CHECK (billable_searches >= 0),
  finished_at timestamptz
);

CREATE INDEX ai_usage_window ON ops.ai_usage (window_day);

-- Web lookup request slots (ADM-11): one counter a day, shared by every pod, taken before a request is sent.
CREATE TABLE ops.ai_window (
  day date PRIMARY KEY,
  used int NOT NULL CHECK (used > 0)
);

GRANT SELECT, INSERT, UPDATE ON ops.ai_usage, ops.ai_window TO ledger_writer;
GRANT SELECT ON ops.ai_usage, ops.ai_window TO ops_reader, people_reader;
