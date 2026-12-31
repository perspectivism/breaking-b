# 0031: Gateway certificate and DNS record

- **Status:** Accepted
- **Date:** 2026-12-11
- **Affected scope:** INF-01, OBS-05, DEP-06; B12, P1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Verified facts](#verified-facts)
- [Related](#related)

## Context and problem statement

[ADR 0014](0014-aks-hosting.md) requires a custom domain and left its certificate's issuer and renewal, and the point at which Hypertext Transfer Protocol Secure (HTTPS) is ready, for B12. The ingress is the Azure Kubernetes Service (AKS) application routing Gateway API implementation. INF-01 allows a Key Vault only for a concrete need.

## Considered options

1. **A Key Vault certificate** the gateway reads through the application routing operator: imported by the operator, or issued by a certificate authority integrated with Key Vault so that it renews itself.
2. **cert-manager with an Automatic Certificate Management Environment (ACME) issuer** such as Let's Encrypt, in the cluster.
3. **A certificate in a Kubernetes Secret** the operator creates by hand.

## Decision outcome

Option 1. It is the path Microsoft documents for this ingress, so it is the concrete need for one Key Vault, which holds nothing else.

- **Issuance:** `deploy.sh` creates the vault and gives the person deploying the Key Vault Certificates Officer role. The operator imports a certificate for the hostname as `breaking-b`, or creates it there from a certificate authority integrated with Key Vault.
- **Renewal:** the gateway names the certificate by its unversioned address, so a renewed version is picked up without a change. An imported certificate is renewed by importing a new version. The certificate expiry alert ([runbook](../runbooks/certificate.md)) warns 14 days before the end.
- **Access:** a managed identity for the gateway's service account reads the certificate (Key Vault Secrets User). When the operator names an Azure Domain Name System (DNS) zone, `deploy.sh` writes the address records with the operator's own access; until 2026-12-31 the gateway's identity did, with a role on the zone ([ADR 0087](0087-less-trust-on-azure.md)). Without a zone, the operator adds the records at their DNS provider; `deploy.sh` prints the address.
- **HTTPS is ready** when the certificate is in the vault, the record resolves to the gateway's address and the gateway reports the listener programmed. Until then `deploy.sh` lists the missing step under what needs attention (DEP-06).

cert-manager would add a component to run and update, and an ACME challenge through this gateway is not something Microsoft documents. A hand-made Secret has no renewal and puts the private key in the cluster's own store.

### Consequences

- Good: no certificate controller to run; renewal is automatic with an integrated authority.
- Bad: an imported certificate needs the operator to import each renewal; the expiry alert is the reminder.
- Bad: the first deployment cannot serve HTTPS until the operator has a certificate.

## Verified facts

From Microsoft Learn, retrieved 2026-12-11, on Transport Layer Security (TLS) and DNS: [DNS and TLS with the application routing Gateway API](https://learn.microsoft.com/azure/aks/app-routing-gateway-api-dns-tls) (the listener's `kubernetes.azure.com/tls-cert-keyvault-uri` and `tls-cert-service-account` options, the Key Vault secrets provider and workload identity it needs, and the `ExternalDNS` resource for Azure DNS zones); [Key Vault roles](https://learn.microsoft.com/azure/key-vault/general/rbac-guide#azure-built-in-roles-for-key-vault-data-plane-operations); [DNS Zone Contributor](https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/networking#dns-zone-contributor).

## Related

- [0014: Hosting on AKS](0014-aks-hosting.md)
- [Deployment design](../specification/deployment.md)
