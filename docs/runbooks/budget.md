# Budget

**Alert** Azure's own budget alert, warning: actual spending reached 80 percent of the budget the deployment created, or the forecast reached 100 percent. Azure emails it to the budget's addresses (`--budget-email`); it does not appear in Grafana, on the **Status** screen or at the webhooks.

Abbreviations: artificial intelligence (AI).

## What it means

The deployment costs more than planned. The budget counts the resource group and, when the person deploying could create a budget on the subscription, the cluster's nodes, which Azure keeps in a resource group of their own ([Prerequisites](../deployment/azure.md#prerequisites)). Otherwise it leaves out the nodes, most of the cost, and `deploy.sh` says so under **Needs attention**. The usual causes are AI use, more nodes than expected, or larger database or storage tiers.

## Check

1. Cost Management in the Azure portal: cost by resource, for the deployment's resource group and the cluster's node resource group (on the cluster's **Properties** page).
2. The **AI** dashboard: estimated cost, tokens and searches.
3. Nodes: the cluster's **Node pools** page in the Azure portal. The **Kubernetes** dashboard shows the pods that run.

## Fix

- AI: lower the daily limits, or turn web lookup or AI off, on **Settings** in administration.
- Compute: from `large`, run `deploy.sh --size standard`, which lowers the number of app nodes and the size of the database server. No deployment changes to or from `small`, whose machines differ: deploy a second one and tear down the first. The database's disk keeps its size, since Azure cannot make one smaller. Stopping the cluster when idle [saves most](../specification/costs.md#spending-less).
- Expected growth: raise the amount with `deploy.sh --budget`.

## Related

- [Costs](../specification/costs.md)
- [Runbooks](README.md)
