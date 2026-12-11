-- How many checks of a dataset have failed since the last one that succeeded: the Ingestion failing alert fires at
-- three (OBS-05). Ingestion's processes exit after each run, so the count lives here, not in a process's metrics.
ALTER TABLE release.dataset ADD COLUMN failed_runs integer NOT NULL DEFAULT 0 CHECK (failed_runs >= 0);
