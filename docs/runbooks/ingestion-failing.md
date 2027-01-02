# Ingestion failing

**Alert** `IngestionFailing`, warning: three checks of a dataset failed in a row. This is also the procedure for recovering failed ingestion (OBS-06).

Abbreviations: Centers for Medicare & Medicaid Services (CMS).

## What it means

The `ingest` CronJob checked the dataset three times and each check failed before it could finish: the publisher's page or file could not be read, or something unexpected went wrong. Pricing keeps using the releases already published; the Status page shows the dataset's older dates.

## Check

[Reaching the cluster](README.md#reaching-the-cluster) covers access for the `kubectl` commands.

1. **Status** in administration: the dataset's last successful check, and open notices, such as a landing page that moved.
2. **Releases**: any release of the dataset held, and why ([reasons](../data-pipeline.md#release-lifecycle)).
3. The run's output: `kubectl logs job/<ingest job> -n breaking-b`. A failure names the dataset and the exception types, never a message, which could quote licensed content.
4. The **Data integrity** dashboard: failed checks since the last success, and in the selected range.

## Fix

| Cause | Do |
| --- | --- |
| CMS site down | Nothing; the next scheduled check tries again |
| Landing page moved | Edit the definition's landing page on **Sources**, or use the paid lookup there ([recovery](../data-pipeline.md#recovery)) |
| File refused or behind an agreement | Download it from CMS and supply it on **Releases** |
| Unexpected error | Retry the release on **Releases**; if it fails again, keep the output and open an issue |

To run a check at once instead of waiting: `kubectl create job --from=cronjob/<ingest cronjob> ingest-now -n breaking-b`. A run stopped midway resumes at the next check. A successful check resets the count and resolves the alert.

## Related

- [Data pipeline](../data-pipeline.md)
- [Runbooks](README.md)
