-- Alerts Prometheus raises, as `api` reads them (OBS-05, ADR 0017): one open row while an alert fires, for a dataset
-- or for none, resolved when it stops. Admins see open ones as notices; each is sent to every webhook at least once if it answers within a day while the alert fires.
-- Only names, datasets and the rule's own summary are kept: never a label value from a request.
CREATE TABLE ops.alert (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  name text NOT NULL CHECK (name ~ '^[A-Z][A-Za-z]{1,63}$'),
  dataset text CHECK (dataset ~ '^[a-z][a-z0-9-]*$'),
  severity text NOT NULL CHECK (severity IN ('critical', 'info', 'warning')),
  summary text NOT NULL CHECK (length(summary) BETWEEN 1 AND 200),
  started_at timestamptz NOT NULL DEFAULT now(),
  resolved_at timestamptz,
  sent_at timestamptz
);

CREATE UNIQUE INDEX alert_open ON ops.alert (name, coalesce(dataset, '')) WHERE resolved_at IS NULL;

GRANT SELECT ON ops.alert TO ops_reader, ops_writer;
GRANT INSERT, DELETE ON ops.alert TO ops_writer;
GRANT UPDATE (resolved_at, sent_at) ON ops.alert TO ops_writer;

-- Each webhook an open alert has reached: one that fails is tried again at the next read without sending to the others
-- again, until every webhook has it or a day has passed (then sent_at is set).
CREATE TABLE ops.alert_delivery (
  alert_id bigint NOT NULL REFERENCES ops.alert (id) ON DELETE CASCADE,
  webhook_id uuid NOT NULL REFERENCES ops.webhook (id) ON DELETE CASCADE,
  delivered_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (alert_id, webhook_id)
);

GRANT SELECT, INSERT ON ops.alert_delivery TO ops_writer;
