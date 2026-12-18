# Restore

Restoring the database from a backup (OBS-06).

Abbreviations: artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT), Kubernetes Event-driven Autoscaling (KEDA), point-in-time restore (PITR).

## Contents

- [Before you start](#before-you-start)
- [Steps](#steps)
- [After the restore](#after-the-restore)
- [Related](#related)

## Before you start

Azure Database for PostgreSQL keeps backups for 7 days, the retention period the deployment sets, and a PITR always [creates a new server](https://learn.microsoft.com/azure/postgresql/backup-restore/concepts-backup-restore#point-in-time-recovery); it never overwrites the old one. A restored database can bring back jobs their owners deleted, CPT content since removed, and permissions since withdrawn, and knows nothing done after the backup. So nothing may use it until it is prepared.

[Reaching the cluster](README.md#reaching-the-cluster) covers access for the `kubectl` commands; annotating KEDA's objects needs Cluster Admin there.

## Steps

1. Stop everything that uses the database. Scale the `api` Deployment to zero; with KEDA, hold it there by annotating its ScaledObject with `autoscaling.keda.sh/paused-replicas: "0"` too. Hold `worker` at zero by annotating its ScaledObject with `autoscaling.keda.sh/paused-replicas: "0"`, since KEDA would otherwise start workers for queued jobs ([pausing autoscaling](https://keda.sh/docs/2.18/concepts/scaling-deployments/#pausing-autoscaling)). Stop every ingest schedule: the `ingest` CronJob, `ingest-requests` (a CronJob without KEDA, a ScaledJob with it) and, with Foundry, `embed`. Where you run Helm yourself, `--set ingest.suspend=true` suspends the CronJobs and pauses the ScaledJob with `autoscaling.keda.sh/paused: "true"` ([ScaledJob specification](https://keda.sh/docs/2.18/reference/scaledjob-spec/)); otherwise suspend each CronJob labelled `app.kubernetes.io/component=ingest` and annotate the ScaledJob. Both KEDA pages were retrieved 2026-12-11. Suspending stops new runs only, so wait until `kubectl get pods -n <namespace> -l app.kubernetes.io/component=ingest` lists none running.
2. Restore the server to the chosen time in the Azure portal or with `az postgres flexible-server restore`, into the same virtual network.
3. On the new server, configure what a restore does not copy: server parameters, private endpoint and network rules, the Microsoft Entra administrator, and the application logins with their database-level permissions ([post-restore tasks](https://learn.microsoft.com/azure/postgresql/backup-restore/concepts-backup-restore#post-restore-tasks)).
4. Point the release's database host at the new server.
5. Run `dotnet BreakingB.Worker.dll migrate` as the `migrate` Job's identity.
6. Run `dotnet BreakingB.Worker.dll restore prepare` once, as a one-off Job with the `api` Deployment's identity and database settings; its login already holds every permission this needs. It deletes every job, turns CPT content off in every channel and for AI, withdraws the license acceptance and AI attestations, and asks for all CPT content to be removed.

   Where you run Helm yourself, steps 4 to 6 are one upgrade: `helm upgrade <release> <chart> --reuse-values --set database.host=<new server> --set restore.prepare=true --set api.replicas=0 --set worker.replicas=0 --set ingest.suspend=true`. Its hooks run `migrate`, then `restore prepare`, before anything rolls out; `restore.resources` sizes the preparation Job. The replica and suspend settings keep the units stopped where no autoscaler holds them (an upgrade would otherwise set the chart's values again); the pause annotations from step 1 hold the rest. At step 8, upgrade again with `--set restore.prepare=false --set ingest.suspend=false` and your usual `api.replicas` and `worker.replicas`.

   **On Azure this procedure is not established yet** ([open item 48](../open-items.md)). Flux runs the chart with the database host the deployment sets, `psql-<name>`, and running `deploy.sh` again sets it back; the restored server is also not among what `teardown.sh` removes. Until the Phase P restore drill settles how the deployment adopts the restored server, these steps cover the Helm path only.

7. Run the `ingest` CronJob once (`kubectl create job --from=cronjob/<ingest cronjob> restore-ingest -n <namespace>`) and wait for it to finish: its first step removes the CPT content from reference data, search and the archive. Then it checks every dataset.
8. Start the units again: scale `api` back up, resume every ingest schedule (`ingest.suspend=false` with Helm), and remove the pause annotations from the ScaledObjects and the ScaledJob.

## After the restore

- An Admin accepts the license text again on **CPT content**, and uploads again any licensed file they had supplied.
- The `ingest` run in step 7 reloads CMS files published since the backup.
- Tell users that their bulk jobs are gone and must be submitted again.
- Delete the old server once the new one is confirmed.

## Related

- [Operations: backup and restore](../specification/operations.md#backup-and-restore)
- [Runbooks](README.md)
