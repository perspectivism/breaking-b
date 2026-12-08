# 0015: Trusting mapping packs, images and secrets

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** ING-15, SEC-05, SEC-13, INF-01, CI-04; B2, B12, B13

## Context and problem statement

Three choices concern what an instance trusts: whether it verifies a signature on mapping packs, whether the cluster refuses unattested images, and whether Azure Key Vault is needed.

## Considered options

- **Mapping packs:** checksum and approval; also a signature checked by the application
- **Images:** verified before release; also an admission policy in the cluster
- **Key Vault:** none; for the certificate only

## Decision outcome

**Mapping packs:** downloaded over verified HTTPS only from this project's GitHub releases; checked against the published checksum, the schema and the application version; run through normal validation; and approved by an Admin by default. The release also gets a GitHub attestation anyone can check by hand. The application does not check it: that needs a new trust library, and a pack is data that cannot run code. The checksum comes from the same place as the pack, so it catches damage, not a compromised release; validation and approval are the defense there. Reopen if automatic application becomes the default.

**Images:** deployed by digest. The release workflow verifies each digest's attestation, and Flux verifies the chart's signature, which fixes the digests. No admission policy: AKS (Azure Kubernetes Service) Image Integrity is [a preview that only audits, and not for production](https://learn.microsoft.com/azure/aks/image-integrity) (retrieved 2026-12-08), and another controller is one more thing to run.

**Key Vault:** only for the gateway's certificate, if [ingress](0014-aks-hosting.md) uses that path. Nothing else is secret.

### Consequences

- Good: no signing keys to keep, and little to run.
- Bad: whoever controls the project's releases can offer a bad pack; an Admin must read the change.
- Bad: someone who can already write to the cluster could run another image.

## Related

- [Threat model](../security/threat-model.md)
