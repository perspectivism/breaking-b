# Upgrade

Moving a deployment to a new Breaking B release, and back if the new one misbehaves.

## Contents

- [How an upgrade runs](#how-an-upgrade-runs)
- [Azure](#azure)
- [Helm into your own cluster](#helm-into-your-own-cluster)
- [Docker Compose](#docker-compose)
- [Going back](#going-back)
- [Troubleshooting](#troubleshooting)
- [Related](#related)

## How an upgrade runs

The `migrate` Job runs before every install and upgrade and applies the new release's database scripts. Scripts only add (expand, then contract), so the previous release keeps working on the newer schema while pods roll over, and after a rollback ([ADR 0007](../adr/0007-migrations.md), an architecture decision record). The host test proves this for every release after the first: in CI it installs the newest release in the commit's history, upgrades, rolls back and checks each step, and a release is published only if that path passed ([Helm](helm.md#host-test)).

**One exception: 0.2.0.** It stores each coding edit pair once ([ADR 0086](../adr/0086-coding-edit-pairs-stored-once.md)). Release 0.1.0 still prices on that schema, but cannot load new coding edit files or delete what a withdrawn license covers, so go back to it only until a corrected 0.2 release is there. The script took 55 seconds with two quarters of edits loaded and wrote about 1.7 GB of temporary files; both grow with the quarters loaded.

The API keeps answering while pods are replaced: a new pod takes traffic once it is ready, and an old one goes on answering for 10 seconds after it is told to stop, while the cluster stops sending it new requests, then finishes those it has. Release 0.1.0 has no such pause, so an upgrade from it can lose a request made in the seconds its pods are replaced; send that request again.

Read the release notes first. A release that needs more than a rerun says so there.

## Azure

Run the new release's `deploy.sh` with the same resource group, as in [Deploy to Azure](azure.md#steps):

```bash
curl -fsSL https://github.com/perspectivism/breaking-b/releases/download/v<version>/deploy.sh | bash -s -- --resource-group rg-breaking-b
```

With several deployments in the group it stops and lists them: add `--name`. It starts from the settings the deployment last ran with, such as its size, hostname, AI models and budget; a flag, variable or config file changes one. It updates the Azure resources and points Flux at the new release's chart and image digest; Flux runs the migrations and rolls the pods. `deploy.sh --show-endpoints` shows when Flux has finished. The database's disk grows as it fills and Azure cannot make it smaller, so an upgrade, or a smaller `--size`, keeps the larger disk. `--size` changes between `standard` and `large`; to or from `small`, [change the machines](#changing-the-machines) first.

Azure Kubernetes Service (AKS) moves the cluster to newer Kubernetes versions, one behind the newest, and new node images on its own, which restarts the app's pods ([stable channel](https://learn.microsoft.com/azure/aks/auto-upgrade-cluster), retrieved 2027-01-01). It starts them only in a weekly window of four hours, from Sunday 07:00 Coordinated Universal Time (UTC); `--update-window Saturday-22:30` moves it. Azure may still act outside the window for an [urgent fix](https://learn.microsoft.com/azure/aks/planned-maintenance). Each upgrade adds one node for a while, so keep quota for one more: `deploy.sh` says when there is not enough.

The database has [its own maintenance](https://learn.microsoft.com/azure/postgresql/configure-maintain/concepts-maintenance) (retrieved 2027-01-02), about once a month, in the first hour of the same window. It restarts the server: people can see errors for a short time, and a job that was being priced goes on afterwards.

### Changing the machines

A size to or from `small`, and another `--node-generation`, need other machines. Azure [changes them in place](https://learn.microsoft.com/azure/aks/resize-node-pool) (retrieved 2027-01-02), one node at a time, by a command of its own. `deploy.sh` stops and prints that command for each node pool, `user` for the app and `system` for AKS's own pods:

```bash
az aks nodepool update -g rg-breaking-b --cluster-name <cluster name> \
  --name user --node-vm-size Standard_D4as_v6
```

It needs Azure CLI 2.93.0 or later and quota for one more node of the new size. When it has finished, run `deploy.sh` again with the new size or generation. For a generation, change both pools. Azure moves from `v5` to `v6` or `v7`, never back. This project has not tried the change yet. Spreading nodes over zones (`--zone-redundant`) cannot change: deploy a second one with a new `--name` and hostname, then tear down the first.

## Helm into your own cluster

```bash
helm upgrade breaking-b oci://ghcr.io/perspectivism/charts/breaking-b --version <version> \
  -n breaking-b -f values-small.yaml -f my-values.yaml --wait --timeout 30m
```

Pass the size preset you installed with, taken from the new chart (`helm pull --untar`); without it, the upgrade falls back to the chart's defaults. [Helm](helm.md) describes the values.

## Docker Compose

```bash
git fetch --tags && git checkout v<version>
docker compose up --build
```

Your data and credentials stay in their volumes.

## Going back

| Situation | Do |
| --- | --- |
| The new release misbehaves; the database is fine | Azure: run the previous release's `deploy.sh` the same way. Helm: `helm rollback breaking-b`. Compose: check out the previous tag and `docker compose up --build`. The schema stays as it is; going back from 0.2.0 to 0.1.0 has [an exception](#how-an-upgrade-runs). |
| A database script failed | The new pods do not roll out, and the previous release still serves. The scripts before the failed one stay applied, since each commits on its own; they only add, so the previous release runs on them ([ADR 0007](../adr/0007-migrations.md)). The failed script's changes were rolled back, or, for one that runs outside a transaction, are safe to run again. Upgrade to a corrected release, which applies the rest; do not restore for this alone. |
| A script destroyed data that cannot be reloaded | Restore the database to a point in time before the upgrade ([runbook](../runbooks/restore.md)). |

Prices can be reloaded from the archive, so damage to them alone never needs a restore.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `helm upgrade` or `helm rollback` stops with `conflict with "kubectl"`, naming `.spec.replicas` | Someone set the number of pods by hand, as with `kubectl scale`, so Helm leaves that field to them and stops. Add `--force-conflicts` to take it back: the chart's own number then applies. With `api.autoscaling.enabled`, the chart never sets the number, so scaling does not conflict. |
| The `migrate` Job fails | Its log names the script; the previous release keeps serving. On Azure, Flux retries three times, then rolls back. |
| Pods stay on the old release | Flux has not reconciled yet, or the upgrade was rolled back; see [Flux](troubleshooting.md#flux). |

## Related

- [ADR 0007: Migrations](../adr/0007-migrations.md)
- [Deploy and roll back runbook](../runbooks/deploy-and-rollback.md)
- [Deploy to Azure](azure.md)
- [Helm](helm.md)
- [Troubleshooting](troubleshooting.md)
