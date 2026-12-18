# Publication failed

**Alert** `PublicationFailed`, critical: publishing a release failed, and the release is held with reason `error` at stage `staged`.

## What it means

Publication is one database transaction, so none of the release is in use: pricing continues with the bundle before it. Usually the database was unavailable or out of space during the transaction.

## Check

[Reaching the cluster](README.md#reaching-the-cluster) covers access for the `kubectl` commands.

1. Azure Database for PostgreSQL: its status, storage and connections in the Azure portal.
2. The `ingest` job's output: `kubectl logs job/<ingest job> -n breaking-b` names the exception types.
3. The **Application** dashboard: database operation time and connections.

## Fix

Fix the database cause, then **Retry** the release on **Releases** in administration, or wait for the next check, which retries it. The alert resolves when the release publishes or is rejected.

## Related

- [Data pipeline: recovery](../data-pipeline.md#recovery)
- [Runbooks](README.md)
