# Restore

Restoring the database from a backup (OBS-06).

Abbreviations: artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT), Kubernetes Event-driven Autoscaling (KEDA), point-in-time restore (PITR).

## Contents

- [Before you start](#before-you-start)
- [Steps](#steps)
- [After the restore](#after-the-restore)
- [Related](#related)

## Before you start

Azure Database for PostgreSQL keeps backups for the retention period the deployment set, 7 days by default, and a PITR always [creates a new server](https://learn.microsoft.com/azure/postgresql/backup-restore/concepts-backup-restore#point-in-time-recovery); it never overwrites the old one. A restored database can bring back jobs their owners deleted, CPT content since removed, and permissions since withdrawn, and knows nothing done after the backup. So nothing may use it until it is prepared.

## Steps

1. Stop everything that uses the database. Scale the `api` Deployment to zero. Hold `worker` at zero by annotating its ScaledObject with `autoscaling.keda.sh/paused-replicas: "0"`, since KEDA would otherwise start workers for queued jobs ([pausing autoscaling](https://keda.sh/docs/2.18/concepts/scaling-deployments/#pausing-autoscaling)). Suspend the `ingest` CronJob, and pause the ScaledJob with `autoscaling.keda.sh/paused: "true"` ([ScaledJob specification](https://keda.sh/docs/2.18/reference/scaledjob-spec/)). Both KEDA pages were retrieved 2026-12-11.
2. Restore the server to the chosen time in the Azure portal or with `az postgres flexible-server restore`, into the same virtual network.
3. On the new server, configure what a restore does not copy: server parameters, private endpoint and network rules, the Microsoft Entra administrator, and the application logins with their database-level permissions ([post-restore tasks](https://learn.microsoft.com/azure/postgresql/backup-restore/concepts-backup-restore#post-restore-tasks)).
4. Point the release's database host at the new server.
5. Run `dotnet BreakingB.Worker.dll migrate` as the `migrate` Job's identity.
6. Run `dotnet BreakingB.Worker.dll restore prepare` once, as a one-off Job with the `api` Deployment's identity and database settings; its login already holds every permission this needs. It deletes every job, turns CPT content off in every channel and for AI, withdraws the license acceptance and AI attestations, and asks for all CPT content to be removed.
7. Run the `ingest` CronJob once (`kubectl create job --from=cronjob/<ingest cronjob> restore-ingest`) and wait for it to finish: its first step removes the CPT content from reference data, search and the archive. Then it checks every dataset.
8. Start the units again: scale `api` back up, resume the `ingest` CronJob, and remove the pause annotations from the worker ScaledObject and the ScaledJob.

## After the restore

- An Admin accepts the license text again on **CPT content**, and uploads again any licensed file they had supplied.
- The `ingest` run in step 7 reloads CMS files published since the backup.
- Tell users that their bulk jobs are gone and must be submitted again.
- Delete the old server once the new one is confirmed.

## Related

- [Operations: backup and restore](../specification/operations.md#backup-and-restore)
- [Runbooks](README.md)
