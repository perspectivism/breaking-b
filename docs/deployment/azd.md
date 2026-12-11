# Deploy with the Azure Developer CLI

The same deployment as [Deploy to Azure](azure.md), started with the Azure Developer command-line interface (CLI), azd, from a clone of the repository: the same Bicep templates, with hooks that run `deploy.sh`'s checks before and its finishing steps after.

## Contents

- [How it works](#how-it-works)
- [Prerequisites](#prerequisites)
- [Steps](#steps)
- [What you get](#what-you-get)
- [Remove it](#remove-it)
- [Troubleshooting](#troubleshooting)
- [Related](#related)

## How it works

`azure.yaml` names `deploy/bicep/main.bicep` and three hooks:

| Hook | What it runs |
| --- | --- |
| `preprovision` | `deploy.sh --parameters-only`: the preflight, the plan with its cost and your confirmation; it creates the resource group and writes the parameters azd deploys to `deploy/bicep/main.parameters.json` (ignored by git), and keeps the generated name and deployment ID in the azd environment |
| `postprovision` | `deploy.sh --after-deployment`: the namespace role for [database access](database-access.md#azure), the certificate import, the wait for Flux, and the summary |
| `predown` | Stops `azd down`, which would delete the whole resource group; use `teardown.sh` instead |

There are no azd services: Flux in the cluster installs the release's Helm chart.

## Prerequisites

Everything [Deploy to Azure](azure.md#prerequisites) lists, plus the Azure Developer CLI, a clone of the repository at a release tag, and `az login` and `azd auth login` as the same account. The hooks run in `sh` and `bash` on Linux or macOS, or in Windows Subsystem for Linux.

## Steps

1. Create an environment and set the resource group and region:

   ```bash
   azd env new breaking-b
   azd env set AZURE_RESOURCE_GROUP rg-breaking-b
   azd env set AZURE_LOCATION eastus2
   ```

2. Set any other answers as `BREAKINGB_*` values; the rest are asked:

   ```bash
   azd env set BREAKINGB_HOSTNAME breaking-b.example.com
   azd env set BREAKINGB_SIZE small
   ```

   [Deploy flags](../reference/deploy-flags.md) lists every name.

3. Deploy:

   ```bash
   azd provision
   ```

Running `azd provision` again updates the same deployment.

## What you get

The same deployment and the same summary as [Deploy to Azure](azure.md#what-you-get), printed by the `postprovision` hook and saved as `~/breaking-b-<deployment ID>.txt`.

## Remove it

Not with `azd down`, which the `predown` hook refuses. Run:

```bash
bash deploy/scripts/teardown.sh --resource-group rg-breaking-b --deployment-id "$(azd env get-value BREAKINGB_DEPLOYMENT_ID)"
```

[Teardown](teardown.md) explains what it deletes.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| "Set the resource group first" | `azd env set AZURE_RESOURCE_GROUP <name>`. |
| The hook stops at a preflight check | As for [deploy.sh](azure.md#troubleshooting). |
| `azd down` says to use `teardown.sh` | Expected; see [Remove it](#remove-it). |

## Related

- [Deploy to Azure](azure.md)
- [Deploy flags](../reference/deploy-flags.md)
- [Teardown](teardown.md)
