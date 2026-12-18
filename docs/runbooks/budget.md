# Budget

**Alert** Azure's own budget alert, warning: actual spending reached 80 percent of the budget the deployment created, or the forecast reached 100 percent. Azure emails it to the budget's addresses (`--budget-email`); it does not appear in Grafana, on the **Status** screen or at the webhooks.

Abbreviations: artificial intelligence (AI).

## What it means

The resource group costs more than planned. The usual causes are AI use, more nodes than expected, or larger database or storage tiers.

## Check

1. Cost Management in the Azure portal: cost by resource for the resource group.
2. The **AI** dashboard: estimated cost, tokens and searches.
3. Nodes: the cluster's **Node pools** page in the Azure portal, or `kubectl get nodes`. The **Kubernetes** dashboard shows the pods that run.

## Fix

- AI: lower the daily limits, or turn web lookup or AI off, on **Settings** in administration.
- Compute: lower the autoscaler maximums in the Helm values, or the node pool's size.
- Expected growth: raise the budget amount, a deployment parameter.

## Related

- [Costs](../specification/costs.md)
- [Runbooks](README.md)
