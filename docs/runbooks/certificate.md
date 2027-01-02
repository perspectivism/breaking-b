# Certificate

**Alert** `Certificate`, critical: the certificate the web app's address serves expires within 14 days.

Abbreviations: architecture decision record (ADR), identity and access management (IAM), Personal Information Exchange (PFX).

## What it means

After it expires, browsers and clients refuse to connect. `api` reads the certificate from its own public address every hour; the **Application** dashboard shows the days left. Grafana has the same certificate under a name of its own, which the alert does not look at.

## Check

The certificate's expiry and issuer, from a browser or `openssl s_client -connect <host>:443 -servername <host>`.

## Fix

The gateway serves a certificate kept in Azure Key Vault ([ADR 0014](../adr/0014-aks-hosting.md)). Import the renewed certificate under the same name, `breaking-b`, which adds a version; the cluster's application routing picks it up ([Microsoft Learn](https://learn.microsoft.com/azure/aks/app-routing-gateway-api-dns-tls)):

```bash
az keyvault certificate import --vault-name <key vault> -n breaking-b -f <certificate file>
```

- **The role:** Key Vault Certificates Officer on the vault, which `deploy.sh` gives only the person who deployed. Someone who may assign roles gives it to others under the vault's **Access control (IAM)**.
- **The names:** the renewed certificate must be for Grafana's hostname as well as the app's, or Grafana stops opening. `openssl x509 -in <certificate file> -noout -ext subjectAltName` lists the names of a PEM file.
- **The file:** the certificate, its chain and the private key in one file ([what the Key Vault takes](../deployment/azure.md#the-certificate-file)). Add `--password` if a PFX file has one.
- **The vault's name:** `az keyvault list -g rg-breaking-b --query "[].name"`.

If renewal was meant to be automatic, check why the issuer did not renew it. The alert resolves within an hour of the new certificate being served.

## Related

- [Deployment design](../specification/deployment.md)
- [Runbooks](README.md)
