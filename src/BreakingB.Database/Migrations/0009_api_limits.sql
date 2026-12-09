-- Rate limits per identity (API-03, ADR 0008): one counter per identity, kind of limit and window,
-- shared by every pod. Unlogged, so a crash only resets the windows it held.
CREATE UNLOGGED TABLE ops.rate_window (
  identity text NOT NULL,
  kind text NOT NULL,
  window_start timestamptz NOT NULL,
  requests int NOT NULL CHECK (requests > 0),
  PRIMARY KEY (identity, kind, window_start)
);

-- Idempotency keys for creating jobs and loads (API-03). A key belongs to the identity that sent it.
-- Only a fingerprint of the request is kept, never the request.
CREATE TABLE ops.idempotency_key (
  identity text NOT NULL,
  key text NOT NULL CHECK (length(key) BETWEEN 1 AND 255),
  fingerprint bytea NOT NULL,
  -- Set while the first request is still arriving; cleared once its result is recorded.
  lease_until timestamptz,
  location text,
  expires_at timestamptz NOT NULL,
  PRIMARY KEY (identity, key),
  CHECK ((lease_until IS NULL) <> (location IS NULL))
);

GRANT SELECT, INSERT, UPDATE, DELETE ON ops.rate_window, ops.idempotency_key TO ops_writer;

-- A caller's request to load releases (ING-23): the jobs it started or joined, and what was refused.
CREATE TABLE ops.load_request (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  requested_by text NOT NULL,
  requested_at timestamptz NOT NULL DEFAULT now(),
  -- One entry per release: its job, or why there is none.
  releases jsonb NOT NULL
);

GRANT SELECT, INSERT ON ops.load_request TO ops_writer;
GRANT SELECT ON ops.load_request TO ops_reader;
