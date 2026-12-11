# Certificate

**Alert** `Certificate`, critical: the certificate the web app's address serves expires within 14 days.

Abbreviations: architecture decision record (ADR).

## What it means

After it expires, browsers and clients refuse to connect. `api` reads the certificate from its own public address every hour.

## Check

The certificate's expiry and issuer, from a browser or `openssl s_client -connect <host>:443 -servername <host>`.

## Fix

The gateway serves a certificate kept in Azure Key Vault ([ADR 0014](../adr/0014-aks-hosting.md)). Put a renewed certificate in the vault as a new version; the cluster's application routing picks it up ([Microsoft Learn](https://learn.microsoft.com/azure/aks/app-routing-gateway-api-dns-tls)). If renewal was meant to be automatic, check why the issuer did not renew it. The alert resolves within an hour of the new certificate being served.

## Related

- [Deployment design](../specification/deployment.md)
- [Runbooks](README.md)
