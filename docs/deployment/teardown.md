# Teardown

Removing an Azure deployment of Breaking B with `teardown.sh`: only what that deployment owns, with your confirmation (TDN-01 to TDN-03).

## Contents

- [What it deletes](#what-it-deletes)
- [Prerequisites](#prerequisites)
- [Steps](#steps)
- [Purging soft-deleted resources](#purging-soft-deleted-resources)
- [Troubleshooting](#troubleshooting)
- [Related](#related)

## What it deletes

`teardown.sh` finds what the deployment owns from the deployment's recorded outputs and from the `breaking-b-deployment` tag in its resource group. Each thing is deleted only while it still shows whose it is:

- **Azure resources** carry the tag with the deployment ID.
- **App registrations** carry the deployment ID and the resource group's ID in their tags, since another subscription in the tenant may use the same deployment ID.
- **The budget alert** names the deployment ID in its notifications, since budgets take no tags.

It never deletes anything else. If it cannot read the deployment's record, or there is a DNS zone and it cannot read the records there or the gateway's address, it stops before deleting anything. A zone given up earlier that it cannot read is reported instead.

| What | How |
| --- | --- |
| The resource group | Deleted whole only if this deployment created it and nothing it does not own is in it |
| Otherwise, each owned resource | Deleted one by one, in dependency order, with retries; the group and everything else in it stay |
| The Azure Kubernetes Service (AKS) node resource group | Azure deletes it with the cluster; `teardown.sh` waits until it is gone |
| Entra app registrations (sign-in, Model Context Protocol (MCP) and Grafana) | Deleted when their tags name this deployment and resource group, or when they name no resource group and the deployment's record lists them; otherwise kept and listed |
| The budget alert | On the subscription, or on the group: deleted when its notifications name the deployment, or with the group that holds it; another budget, even with the same name, is kept, and so is the group holding it |
| Role assignments outside the group | Deleted: the namespace role `deploy.sh` gave the person deploying |
| The gateway's address in the A records `deploy.sh` wrote in your Azure Domain Name System (DNS) zones (with `--dns-zone`), for names and zones given up since too | Removed; a record that now points somewhere else is kept |

Records you added at another DNS provider are yours to delete, and `teardown.sh` ends by naming the hostnames they would be for. Delete them at once: Azure may give the address to someone else, who could then answer under your name.

Azure also keeps a history of deployments: the entries made on the subscription, named `budget-<deployment ID>-…`, stay. They cost nothing and hold no secrets; delete them under **Deployments** in the Azure portal if you like.

**The database and its backups are deleted permanently.** Before confirming, export the settings if you may want them again: sign in as an Admin, open **Settings**, and choose **Export settings**. `teardown.sh` prints the address.

The Key Vault and the Foundry resource stay soft-deleted for their retention period (7 days for the Key Vault), which keeps their names taken. [Purge them](#purging-soft-deleted-resources) to reuse the names at once.

## Prerequisites

- A terminal of your own (Linux, macOS, or Windows Subsystem for Linux (WSL)) with bash 5 or later, the Azure command-line interface (CLI) and jq, or Azure Cloud Shell, which has both. Deleting takes a while, and Cloud Shell ends a session after 20 minutes without typing; if the session or terminal ends, Azure carries on deleting, and running the same command again finishes and checks what is left. `teardown.sh` prints that command before it starts deleting.
- Owner, or Contributor with Role Based Access Control Administrator, on the resource group; Reader on the subscription, to see that the cluster's node resource group is gone, or the first two there when the budget alert is on the subscription; DNS Zone Contributor on the DNS zone `deploy.sh` wrote records in; and the right to delete the app registrations (their owner, or an Application Administrator).
- `teardown.sh` from the same release as the deployment, or from the repository.

## Steps

1. Run it with the resource group and the deployment ID from the deployment summary:

   ```bash
   curl -fsSLO https://github.com/perspectivism/breaking-b/releases/download/v<version>/teardown.sh
   bash teardown.sh --resource-group rg-breaking-b --deployment-id <deployment ID>
   ```

   With a single deployment in the subscription, the ID is found from the tags.

2. Read the list of what it will delete and what it will keep, then type the deployment ID to confirm. `--yes` skips this confirmation.
3. At the end it checks again: resources tagged with the deployment ID, the app registrations, the resource group it created, the node resource group, the role assignments and the gateway's address in the A records. It prints **Nothing left**, or lists every deletion that failed, everything still present and everything it could not read, and exits with status 1.

## Purging soft-deleted resources

```bash
bash teardown.sh --resource-group rg-breaking-b --deployment-id <deployment ID> --purge
```

After the deletion it lists the deployment's soft-deleted Key Vault, Foundry resource and app registrations, asks you to type `purge`, even with `--yes`, then purges them. The list shows each one's original resource ID. It finds them by the deployment ID and the resource group they were in, so it also works after an earlier teardown without `--purge`, and leaves another group's deployment with the same ID alone. This cannot be undone.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| "Nothing left" is not printed | A deletion failed or is still running; run `teardown.sh` again, which deletes only what is left. |
| The resource group stays | It holds something this deployment does not own, or it existed before; the list shows what was kept. |
| It stops at the DNS zone's records | You may not read them. Ask the zone's Owner for DNS Zone Contributor on it, then run `teardown.sh` again; nothing was deleted. |
| The node resource group "could not be read" | You have no role that reaches it. Ask for Reader on the subscription and run `teardown.sh` again, or ask someone who has it whether the group is gone: Azure removes it with the cluster. |
| An app registration stays | You are not its owner or an Application Administrator; ask one to delete it in the Entra admin center. Or `teardown.sh` could not show it is this deployment's (the warning names the resource group it belongs to, if any). Check the tags in the app's **Manifest** in the Entra admin center, and delete it there if nothing uses it. |
| "the cluster is gone, so whether that was its gateway's address cannot be told" | An earlier teardown deleted the cluster but not its address in your DNS zone. Delete the A records it names if nothing else uses them. |
| A new deployment says the name is taken | The soft-deleted Key Vault or Foundry resource still holds it; purge it as above, or choose another `--name`. |

## Related

- [Deploy to Azure](azure.md)
- [Deploy flags](../reference/deploy-flags.md)
- [Deployment design](../specification/deployment.md)
- [Troubleshooting](troubleshooting.md)
