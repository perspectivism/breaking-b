# Deployment

Every way to run Breaking B, and what the license asks of operators.

Abbreviations: Centers for Medicare & Medicaid Services (CMS), command-line interface (CLI).

## Contents

- [Paths](#paths)
- [Operating a deployment](#operating-a-deployment)
- [License obligations for operators](#license-obligations-for-operators)
- [Related](#related)

## Paths

| Path | For | Needs | Doc |
| --- | --- | --- | --- |
| Deploy to Azure | An organization's instance; the primary path | An Azure subscription, a domain you own with a certificate for it, and a terminal with the Azure command-line interface (CLI), jq and curl, or Azure Cloud Shell | [azure.md](azure.md) |
| Azure Developer CLI (azd) | The same deployment, from a clone | The Azure Developer CLI | [azd.md](azd.md) |
| Helm into an existing cluster | Your own Kubernetes, PostgreSQL and identities | Kubernetes, Helm, Azure Database for PostgreSQL with Microsoft Entra ID | [helm.md](helm.md) |
| Docker Compose | Trying it on your machine; development | Docker | [docker-compose.md](docker-compose.md) |

After any of them: [first-run setup](first-run.md).

## Operating a deployment

- [Upgrade](upgrade.md): a new release, and going back.
- [Teardown](teardown.md): removing an Azure deployment.
- [Database access](database-access.md): read-only access, locally and on Azure.
- [Troubleshooting](troubleshooting.md), and the [runbooks](../runbooks/README.md) for each alert.
- [Deploy flags](../reference/deploy-flags.md): every option of `deploy.sh`, `teardown.sh` and `db-connect.sh`.

## License obligations for operators

Breaking B is licensed under the GNU Affero General Public License version 3 (AGPL-3.0-only). This summary is not legal advice; the [license](../../LICENSE) is what applies.

- **Running it for others over a network (section 13).** If you modify Breaking B and people use your modified version over a network, you must offer them its corresponding source. The About page links the source: an image built from an exported snapshot of a commit (`scripts/build/image.sh`, as releases are built) links that commit; every other build shows **Local build**, and you set the link with the Helm value `sourceUrl` or the Compose variable `BREAKINGB_SOURCE_URL`, naming a source archive or a public fork commit (LIC-07). Running an unmodified release needs no action: its About page links the release's commit.
- **Distributing images (section 6).** If you give a Breaking B image to anyone else, you must also provide its corresponding source, for example by pointing to the same commit or archive, and keep `LICENSE` and `NOTICE` in the image (they are in `/app`).
- **The base image.** The runtime image is built on Microsoft's .NET ASP.NET Core image for Ubuntu (`mcr.microsoft.com/dotnet/aspnet`, noble-chiseled). .NET's license and third-party notices are in it, under `/usr/share/dotnet`. Its Ubuntu packages are listed with their versions and licenses in each release's software bill of materials (SBOM, SEC-05); their source is in Ubuntu's archive, as Microsoft's [instructions for finding Linux legal metadata](https://aka.ms/mcr/osslinuxmetadata) and [.NET image licensing details](https://github.com/dotnet/dotnet-docker/blob/main/documentation/image-artifact-details.md) explain (retrieved 2026-12-11). Keep those notices intact when you rebuild or redistribute.
- **Other images** the chart and Compose use (PostgreSQL with pgvector, Prometheus, Grafana, kube-state-metrics) are pulled from their publishers by digest; their licenses come with them.

## Related

- [Architecture overview](../architecture/overview.md)
- [Data licensing](../data-licensing.md): CMS data and Current Procedural Terminology (CPT) content
- [Deployment design](../specification/deployment.md)
- [Scaling](../architecture/scaling.md)
