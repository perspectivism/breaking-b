-- What Microsoft's price list says each model in use costs (OBS-03, ADR 0084), for the estimated cost on the AI
-- dashboard. One row per model and kind of use, with web searches under the model 'web search'.
CREATE TABLE ops.model_price (
  model text NOT NULL CHECK (length(model) BETWEEN 1 AND 200),
  kind text NOT NULL CHECK (kind IN ('input', 'output', 'search')),
  region text NOT NULL,
  deployment_type text NOT NULL,
  -- US dollars per million tokens, or per 1,000 searches; null when the list has no single price for it.
  usd numeric CHECK (usd >= 0),
  -- When usd was last read.
  read_at timestamptz,
  checked_at timestamptz NOT NULL,
  PRIMARY KEY (model, kind),
  CHECK ((usd IS NULL) = (read_at IS NULL))
);

GRANT SELECT ON ops.model_price TO ops_reader, ops_writer;
GRANT INSERT, UPDATE ON ops.model_price TO ops_writer;
