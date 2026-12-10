-- Web lookup (AI-04, AI-16, MCP-01, SEC-06). Breaking B keeps only its own records: the pages it fetched (address,
-- publisher and fingerprint, never their words) and the findings it read from them. Nothing the search service returns
-- (result lists, titles, snippets, summaries) is stored (ADR 0012, open item 36).

-- A web lookup's attempts share a batch, whose request limit and search threshold count them; each attempt reserves
-- searches until its reply says how many it made.
ALTER TABLE ops.ai_usage
  ADD batch_id uuid,
  ADD reserved_searches int CHECK (reserved_searches >= 0);
CREATE INDEX ai_usage_batch ON ops.ai_usage (batch_id) WHERE batch_id IS NOT NULL;

-- A page Breaking B fetched itself: what a finding links to (AI-07).
CREATE TABLE search.fetched_page (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  url text NOT NULL CHECK (url ~ '^https://' AND length(url) <= 2048),
  publisher_kind text NOT NULL CHECK (publisher_kind IN ('cms', 'contractor', 'other')),
  publisher text NOT NULL CHECK (length(publisher) BETWEEN 1 AND 253),
  content_type text NOT NULL CHECK (length(content_type) BETWEEN 1 AND 100),
  sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
  byte_length int NOT NULL CHECK (byte_length >= 0),
  -- Whether the page may hold Level I content (DOC-02); findings from it are then served only where CPT is.
  level_one text NOT NULL CHECK (level_one IN ('absent', 'unknown')),
  retrieved_at timestamptz NOT NULL
);

CREATE INDEX fetched_page_url ON search.fetched_page (url, retrieved_at DESC);

-- A finding: what Breaking B read from a fetched page and checked against it. Never the search phrase, a ZIP code or
-- anything from an upload (BULK-08); a place is kept as the state, contractor and locality resolved from it.
CREATE TABLE search.lookup_finding (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  kind text NOT NULL CHECK (kind IN ('code', 'description', 'rate')),
  -- The caller who ran the lookup. An unverified finding is theirs alone.
  owner text NOT NULL CHECK (length(owner) BETWEEN 1 AND 200),
  status text NOT NULL CHECK (status IN ('verified', 'unverified')),
  -- Shared across the instance: verified, and the source's terms permit reuse (AI-16).
  shared boolean NOT NULL DEFAULT false CHECK (NOT shared OR status = 'verified'),
  code text NOT NULL CHECK (code ~ '^[A-Z0-9]{5}$'),
  date_of_service date NOT NULL,
  description text CHECK (length(description) BETWEEN 1 AND 1000),
  amount numeric(12, 2) CHECK (amount > 0),
  amount_type text CHECK (amount_type IN ('feeSchedule', 'paymentLimit', 'contractorFee')),
  unit text CHECK (length(unit) <= 100),
  effective_from date,
  effective_to date CHECK (effective_to >= effective_from),
  payment_system text CHECK (payment_system ~ '^[a-z_]{1,40}$'),
  state text CHECK (state ~ '^[A-Z]{2}$'),
  contractor text CHECK (contractor ~ '^[0-9A-Z]{1,10}$'),
  locality text CHECK (locality ~ '^[0-9A-Z]{1,10}$'),
  setting text CHECK (setting IN ('facility', 'nonFacility', 'notApplicable')),
  modifiers text[] NOT NULL DEFAULT '{}',
  -- The words on the page that state it, at most 200 characters (Web IQ display terms, ADR 0012).
  quote text NOT NULL CHECK (length(quote) BETWEEN 1 AND 200),
  -- What failed when it is not verified, for the person deciding whether to use it.
  unverified_because text[] NOT NULL DEFAULT '{}',
  page_id uuid NOT NULL REFERENCES search.fetched_page,
  model_version text CHECK (length(model_version) <= 200),
  prompt_version text NOT NULL CHECK (length(prompt_version) BETWEEN 1 AND 40),
  created_at timestamptz NOT NULL,
  expires_at timestamptz NOT NULL CHECK (expires_at > created_at),
  retired_at timestamptz,
  retired_reason text CHECK (retired_reason IN ('release_loaded', 'page_changed', 'cpt_removed', 'cpt_withdrawn')),
  CHECK ((retired_at IS NULL) = (retired_reason IS NULL)),
  CHECK (kind <> 'rate' OR (amount IS NOT NULL AND amount_type IS NOT NULL))
);

CREATE INDEX lookup_finding_key ON search.lookup_finding (code, kind) WHERE retired_at IS NULL;

-- A lookup an agent asked for over MCP, waiting for its person to confirm it in the web app (MCP-01). It holds what
-- would be sent, already resolved from any ZIP code, and then the outcomes.
CREATE TABLE ops.lookup_approval (
  id uuid PRIMARY KEY DEFAULT uuidv7(),
  owner text NOT NULL CHECK (length(owner) BETWEEN 1 AND 200),
  items jsonb NOT NULL,
  created_at timestamptz NOT NULL,
  expires_at timestamptz NOT NULL CHECK (expires_at > created_at),
  confirmed_at timestamptz,
  outcome jsonb
);

-- The search tables take the schema's default grants.
GRANT SELECT, INSERT, UPDATE ON ops.lookup_approval TO ops_writer;
GRANT SELECT ON ops.lookup_approval TO ops_reader;
