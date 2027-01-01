# Deploy and roll back

Safe deployments and rollback (OBS-06).

## How a deployment stays safe

- The `migrate` Job runs before the new version starts. If it fails, the rollout does not start and the old version keeps serving.
- Migrations keep the schema usable by the previous version (DB-05), so the old version runs on the new schema.
- `api` replaces pods one at a time. A new pod takes traffic only after its readiness probe passes, which needs a loaded snapshot; if it never passes, the rollout stops and the old pods keep serving.
- A PodDisruptionBudget lets node maintenance take down one `api` pod at a time; with two or more, one keeps answering.

## Before

Read the release notes for migrations that cannot be reversed or that lock tables while they run; `0024_code_search.sql` rewrites the code tables, so searches wait until it finishes. Upgrading 0.1.0 to 0.2.0 rewrites the coding edit pairs: allow a minute or more and about 2 GB of free database storage for two quarters loaded, and more with more. Then check the **Application** dashboard so a change after the deployment is noticed.

## Roll back

Deploy the previous chart version with the same values. Rolling back keeps the newer schema, which the previous version can use; the one exception is 0.1.0 after 0.2.0, where new coding edits and the removal of content after a withdrawn license wait until the upgrade is repeated ([ADR 0086](../adr/0086-coding-edit-pairs-stored-once.md)). A failed migration is fixed forward; restore only if data was damaged ([restore](restore.md)).

After either, watch the **Application** and **Kubernetes** dashboards until error rate and latency are back to normal.

## Related

- [Deployment design: Helm chart](../specification/deployment.md#helm-chart)
- [Runbooks](README.md)
