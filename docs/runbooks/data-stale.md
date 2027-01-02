# Data stale

**Alert** `DataStale`, warning: a dataset Breaking B may retrieve, and that is not paused, has had no successful check for 2 days past its schedule (3 days with the default daily check).

## What it means

Either checks are failing, which usually raises [Ingestion failing](ingestion-failing.md) first, or checks are not running at all. Pricing continues with the data already published. A dataset that has never had a successful check has no age, so this alert cannot fire for it. After a fresh install, [Ingestion failing](ingestion-failing.md) fires only if checks run and fail; if the CronJob never runs, no alert fires, and **Status** shows its last check as **Never**.

## Check

[Reaching the cluster](README.md#reaching-the-cluster) covers access for the `kubectl` commands.

1. The **Kubernetes** dashboard: time since each schedule last succeeded. Over two hours for `ingest` means that it is not running or keeps failing; failed job runs are listed beside it.
2. `kubectl get cronjobs,jobs -n breaking-b`: whether the CronJob is suspended, or its jobs fail to start (image, identity or quota).
3. **Settings** in administration: the check interval, and whether the dataset should be paused.

## Fix

- Jobs not starting: fix what `kubectl describe job/<ingest job> -n breaking-b` reports, then run a check at once with `kubectl create job --from=cronjob/<ingest cronjob> ingest-now -n breaking-b`.
- Checks failing: follow [Ingestion failing](ingestion-failing.md).
- A dataset no longer needed: pause it on **Settings**; paused datasets are not alerted on.

## Related

- [Data pipeline: settings](../data-pipeline.md#settings)
- [Runbooks](README.md)
