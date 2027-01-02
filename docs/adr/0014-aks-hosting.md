# 0014: Hosting on AKS

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** INF-01, K8S-01, K8S-02, SCL-01 to SCL-03, SEC-12, DB-09, CI-05; B12, P1, P3

## Context and problem statement

Spec 2 fixes Azure Kubernetes Service (AKS), Bicep, Helm and Flux, and leaves ingress, access to the cluster's application programming interface (API) server and node scaling. Microsoft facts were retrieved on 2026-12-08; nothing has been deployed.

## Considered options

- **Platform:** AKS; Azure Container Apps; Azure App Service; one virtual machine
- **Ingress:** the application routing Gateway API; Application Gateway for Containers; managed NGINX (excluded by the spec)
- **API server:** public with allowed addresses; private
- **Nodes:** cluster autoscaler; node auto-provisioning

## Decision outcome

**Platform:** AKS, as the spec requires. **This is an operational and infrastructure choice, not one production needs:** the workload is a web process, a queue worker and scheduled jobs, which Azure Container Apps or even one machine could run for less effort. AKS gives the same chart locally, on any Kubernetes and in Azure, with network policies, in-cluster monitoring and delivery from Git. Its operational cost is upgrades, node pools and a [monthly bill](../specification/costs.md) even when idle.

| Tool | Why | Alternative |
| --- | --- | --- |
| Bicep | Azure's own language; no state file to protect | Terraform: a state file to host |
| Helm | One chart for every cluster, with rollback | Plain manifests: no packaging |
| Flux | Pulls from inside, so deployment needs no access to the API server | Pushing from a script or pipeline, which does |

**Ingress:** the [application routing Gateway API](https://learn.microsoft.com/azure/aks/app-routing-gateway-api). It is managed by AKS and adds no separate Azure gateway. It has no rate or request size limits, so the application enforces both.

**Name and certificate.** The automated path syncs [a Key Vault certificate and manages records in an Azure DNS zone](https://learn.microsoft.com/azure/aks/app-routing-gateway-api-dns-tls) (Domain Name System). No source was found for automatic certificates on an Azure DNS label with it. So the maintainer chose to **require a custom domain** (2026-12-08), which [interactive agent sign-in](0011-sign-in.md) needs anyway. Its certificate's issuer and renewal are settled before B12. Breaking B does not use the managed records ([ADR 0087](0087-less-trust-on-azure.md)).

**API server:** public, limited to allowed addresses, with Entra sign-in and local accounts off. A private cluster would need a jump host or a connected network for every operator.

| Needs to work | How |
| --- | --- |
| `deploy.sh` from Cloud Shell, and the deploy workflow | Azure Resource Manager alone: Bicep installs Flux, which pulls the chart from inside. Progress is read from Azure. No address is allowed for either |
| A cluster command, if one is needed | [`az aks command invoke`](https://learn.microsoft.com/azure/aks/access-private-cluster), through Azure |
| `db-connect.sh` | Adds the caller's current address, opens the tunnel, then removes only that address, on failure too |

With no addresses given, the list holds the [placeholder](https://learn.microsoft.com/azure/aks/api-server-authorized-ip-ranges) that allows only the cluster's own outbound address; `db-connect.sh` replaces it when adding the first address and puts it back when removing the last, since an empty list would open the server to everyone. This is the design from documentation; P1 and DS-19 prove it. Two things to watch: changing the list updates the cluster and may be slow, and two operators connecting at the same moment could overwrite each other, so the script rereads the list after each change.

**Nodes:** the cluster autoscaler. A cluster with node auto-provisioning [cannot be stopped](https://learn.microsoft.com/azure/aks/node-auto-provisioning#limitations-and-unsupported-features), and DEP-06 gives operators a stop command to save money. The system pool is a separate pool of two to three D4as v6 nodes in every size, tainted for AKS's own pods: [system pools](https://learn.microsoft.com/azure/aks/use-system-pools#system-and-user-node-pools) need at least two nodes of at least 4 virtual central processing units (vCPUs) (retrieved 2026-12-18). Letting Small's app share a two-node system pool would cost less, but would put application pods beside critical system pods, which Microsoft advises against. Azure changes a pool's machines [in place](https://learn.microsoft.com/azure/aks/resize-node-pool) (retrieved 2027-01-02), but only in a request that changes nothing else, so `deploy.sh` stops an update whose cluster has other machines and gives the command.

### Consequences

- Good: no jump host or firewall to pay for, and the cluster can be stopped.
- Bad: the API server has a public address, though closed to others.
- Bad: operators need a domain they own, verified in their tenant for agent sign-in.

## Related

- [Deployment design](../specification/deployment.md)
- [0019: Zone redundancy](0019-zone-redundancy.md)
