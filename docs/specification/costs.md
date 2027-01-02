# Cost estimates

What running Breaking B on Azure might cost. **These are estimates, not measurements.** P5 replaces them with observed costs, and keeps measured bills apart from monthly projections.

## Contents

- [Monthly estimate](#monthly-estimate)
- [Unit prices](#unit-prices)
- [Not included](#not-included)
- [AI](#ai)
- [Optional security features](#optional-security-features)
- [Spending less](#spending-less)
- [Related](#related)

## Monthly estimate

In US dollars, East US 2, pay as you go, 730 hours, with nodes at their starting count. [Size presets](deployment.md#size-presets) defines each.

| Item | Small | Standard | Large |
| --- | --- | --- | --- |
| Azure Kubernetes Service (AKS) control plane | 0 (see below) | 73 | 73 |
| Nodes | 332 | 531 | 797 |
| Node disks, 128 GiB each | 54 | 72 | 108 |
| PostgreSQL server | 50 | 130 | 260 |
| PostgreSQL storage | 4 | 7 | 15 |
| Load balancer and two addresses | 26 | 26 | 26 |
| **Total** | **about 470** | **about 840** | **about 1,280** |

Of the total, the deployment's own resource group holds only the database server and its storage: about $54, $137 and $275. A budget on that group counts no more than that ([budget alerts](../runbooks/budget.md)).

Nodes are the two D4as v6 nodes of the system pool, which AKS requires in every size, and the app's starting nodes: one D2as v6 for Small, two and four D4as v6 for Standard and Large. The v6 generation costs about 6 percent more than v5, and is the default because a subscription can have no quota for v5 at all; `deploy.sh --node-generation` chooses v5 or v7, which costs the same as v6 (retrieved 2027-01-01). Each has the disk AKS gives a node of its size by default, a [128 GiB Premium SSD](https://learn.microsoft.com/azure/aks/concepts-storage#default-os-disk-sizing-in-aks). The two addresses are the web app's and the one the cluster calls out from. The database's disk grows when it fills, and its cost with it. Autoscaling adds nodes under load, so a busy month costs more. The [budget alert](../runbooks/budget.md) counts nodes only when the person deploying may create budgets on the subscription.

**Uncertain:** Microsoft's documentation says the [Free tier has no cluster management charge](https://learn.microsoft.com/azure/aks/free-standard-pricing-tiers), but its price list has, since October 2026, a meter named `FreeTierInfrastructureCost` at $0.05 an hour. If it applies, Small costs about $37 more. To be checked on a real bill in P5.

## Unit prices

From the [Azure Retail Prices service](https://prices.azure.com/api/retail/prices), retrieved 2026-12-08, the disk 2026-12-29 and the nodes 2027-01-01, for East US 2. The load balancer is the lower of the prices listed across regions.

| Meter                           | Price                       |
| ------------------------------- | --------------------------- |
| D2as v6 node, Linux             | $0.0908 an hour             |
| D4as v6 node, Linux             | $0.182 an hour              |
| AKS Standard tier               | $0.10 an hour               |
| Premium SSD P10 disk, LRS       | $17.92 a month              |
| PostgreSQL B2s                  | $0.068 an hour              |
| PostgreSQL Dds v5, 2 and 4 vCPU | $0.178 and $0.356 an hour   |
| PostgreSQL storage              | $0.115 per GB a month       |
| Load balancer, first rules      | $0.025 an hour              |
| Public address, each            | $0.005 an hour              |
| Blob storage, hot               | about $0.018 per GB a month |

## Not included

Taxes and discounts; network traffic out of Azure; backups beyond the included amount; disk operations; disks for Prometheus and Grafana; the file archive (cents per GB); a custom domain and its certificate, and the Key Vault that holds it ([ADR 0031](../adr/0031-gateway-certificate.md)); Defender and audit logs, off by default ([below](#optional-security-features)).

## AI

Artificial intelligence (AI) is optional and billed by use, so what it costs depends on how much people use it. Prices per million tokens in East US 2 for Data Zone Standard deployments, from the [Azure Retail Prices service](https://prices.azure.com/api/retail/prices), retrieved 2026-12-31:

| Model | Input | Output |
| --- | --- | --- |
| `gpt-6-luna`, the default for explanations | $0.11 | $0.55 |
| `gpt-6-sol`, the default for proposals | $2.20 | $11.00 |
| `gpt-5.4-mini` | $0.825 | $4.95 |
| `text-embedding-3-small`, the default for search by meaning | $0.022 |  |

The AI dashboard in Grafana estimates the cost of your own use. Breaking B reads the prices of the models it uses from the same service every day, and again when a model changes ([ADR 0084](../adr/0084-what-ai-costs.md)).

[Prompt Shields](../ai-features.md#prompt-shields) is not expected to add a charge. Microsoft support [says](https://learn.microsoft.com/en-us/answers/questions/5841263/are-content-filters-billed-if-activated-on-an-ai-f) that filters set on a Global Standard deployment are included in the token price, and that only the separate Content Safety service is billed by use (retrieved 2027-01-02). Microsoft's pricing pages do not say so, other replies there disagree, and this project has not yet checked it on a bill ([open item 122](../open-items.md)). To check yours, open **Cost Management > Cost analysis** in the Azure portal, group by **Meter**, and look for Content Safety.

Web lookup, on once an Admin turns AI on unless unticked, costs [$7 per 1,000 calls](https://learn.microsoft.com/en-us/web-iq/resources/pricing) (retrieved 2026-12-08) when the search uses Web IQ. At the default limits of 300 requests a day and 3 searches each, an estimate for an office of about 10 billers, that is at most about $6.30 a day, assuming one tool call is one billed call, which is not yet confirmed. Model tokens are extra. A question in **Ask about this price** that nothing here answers is one such request.

## Optional security features

Both are off by default and turned on with `deploy.sh` (SEC-15):

| Feature | Flag | What it costs |
| --- | --- | --- |
| Microsoft Defender for Cloud threat protection on the database server | `--defender on` | Billed by Defender for Cloud as "Microsoft Defender for PostgreSQL"; its [pricing page](https://azure.microsoft.com/pricing/details/defender-for-cloud/) showed no amount when retrieved on 2026-12-11, so no estimate is given |
| Database audit logs of schema and role changes (`pgaudit`) | `--audit-logs on` | No separate charge was found. The logs are kept 7 days: about an hour on the server's disk, then in its backup storage ([Microsoft Learn](https://learn.microsoft.com/azure/postgresql/monitor/how-to-configure-server-logs), retrieved 2026-12-11), which counts toward backups beyond the included amount. Turning them on restarts the server once |

## Spending less

- Stop the cluster when idle: nodes stop billing, while disks, the database, the load balancer and the address continue.
- The database can be stopped too, for a limited time.
- Run locally with Docker Compose at no Azure cost.

## Related

- [Deployment design](deployment.md)
- [Design values](non-functional-requirements.md#design-values)
