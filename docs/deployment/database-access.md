# Database access

How to look at Breaking B's PostgreSQL database yourself, read-only by default, locally and on Azure (DB-09).

Abbreviations: application programming interface (API).

## Contents

- [Local](#local)
- [Azure](#azure)
- [Visual Studio Code](#visual-studio-code)
- [Troubleshooting](#troubleshooting)
- [Related](#related)

## Local

The Docker Compose stack publishes PostgreSQL on `127.0.0.1` only (port 5432, or `BREAKINGB_POSTGRES_PORT`), database `breakingb`. Each login's password is generated into its own Docker volume ([local credentials](docker-compose.md#local-credentials)); use the read-only `breakingb_reader` login.

**Inside the stack**, with no password:

```bash
docker compose exec postgres psql -U breakingb_reader -d breakingb
```

PostgreSQL trusts connections from inside its own container, so this works for any login; only someone who can already run Docker commands can use it.

**From the host**, with psql or another client: read the reader's password from its volume into the environment of one command, so it is neither printed nor saved:

```bash
PGPASSWORD="$(docker run --rm -v breaking-b_secrets-reader:/s:ro --entrypoint cat \
  pgvector/pgvector:0.8.7-pg18 /s/password)" \
  psql "host=127.0.0.1 port=5432 dbname=breakingb user=breakingb_reader"
```

To give the reader a new password, see [reset one unit's password](docker-compose.md#local-credentials).

## Azure

The database has private networking and accepts only Microsoft Entra ID sign-in. Nothing outside the cluster's network reaches it, so `deploy/scripts/db-connect.sh` opens a temporary path through the cluster and connects with your own Entra token:

1. Adds your public Internet Protocol version 4 (IPv4) address to the cluster's allowed addresses. A new address can take up to two minutes to reach the API server, so the first cluster command is retried for that long.
2. Starts a relay pod in the `breaking-b` namespace from the API's own image, with no service account token and the Restricted Pod Security settings; it relays every connection you open to the database until the script ends, and stops after 8 hours at the latest.
3. Forwards `127.0.0.1:15432` on your machine to the relay.
4. Runs psql with an Entra access token as the password and `sslmode=verify-full`.

Ctrl+C in psql cancels the running query and keeps the connection. When psql exits, or the script fails or is interrupted, it removes the relay pod and your address, also when it was interrupted while Azure was adding the address. If it cannot reread the allowed addresses, or the cluster is still being updated, it says your address may remain and prints the command to remove it.

**Prerequisites:**

- Bash 5 or later, the Azure command-line interface (CLI), jq, kubectl, kubelogin (`az aks install-cli` installs both) and psql 16 or later. Azure Cloud Shell has them all; `db-connect.sh` lists any that are missing.
- Contributor on the cluster, to change its allowed addresses.
- The Azure Kubernetes Service RBAC Writer role (RBAC: role-based access control) on the cluster's `breaking-b` namespace. `deploy.sh` gives it to the person who deploys, never to a service principal, such as a pipeline's identity; give it to others in the Azure portal, under the cluster's **Access control (IAM)**, scoped to the namespace. Writer can also run pods as any service account in that namespace, `migrate`, the database administrator, included, so whoever holds it can read and change everything in the database, whatever their database role; give it only to people who operate the deployment.
- A database login: you, or a group you are in, on the deployment's readers list (`--readers` in [deploy.sh](azure.md), or `BREAKINGB_READERS`). Readers have read-only access. `deploy.sh` never removes a reader; [Run it again](azure.md#run-it-again-or-change-settings) says how.

**Connect:** each release has `db-connect.sh` as an asset, like `deploy.sh`; from a clone it is `deploy/scripts/db-connect.sh`.

```bash
curl -fsSLO https://github.com/perspectivism/breaking-b/releases/download/v<version>/db-connect.sh
bash db-connect.sh --resource-group rg-breaking-b
```

With one deployment in the subscription, the deployment is found from its tags; otherwise add `--deployment-id`. To sign in as a group you are in, pass `--user "<group name>"`. Arguments after `--` go to psql:

```bash
bash db-connect.sh --resource-group rg-breaking-b -- -c 'select count(*) from ref.hcpcs_code'
```

Every option is in [deploy flags](../reference/deploy-flags.md).

## Visual Studio Code

The PostgreSQL extension for Visual Studio Code connects to the same addresses:

- **Local:** server `127.0.0.1`, port 5432, database `breakingb`, user `breakingb_reader`, the password from the reader's volume (above).
- **Azure:** use psql through `db-connect.sh`. The tunnel ends at `127.0.0.1`, while the server's certificate names the database server; psql checks the certificate against that name (`host` and `hostaddr` together). Whether the extension can do the same has not been verified ([open items](../open-items.md)), and connecting without certificate verification is not recommended.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `password authentication failed` locally | The reader's password changed after you read it; read it again. |
| `db-connect.sh` stops at the allowed addresses | You lack Contributor on the cluster, or your address differs from what OpenDNS reports (a proxy or virtual private network (VPN)); pass `--address`. |
| `db-connect.sh` says the last run did not finish | The last `deploy.sh` run failed. Run it again with the same settings until it succeeds. |
| `db-connect.sh` cannot create the relay pod | You lack the RBAC Writer role on the `breaking-b` namespace. |
| `role "<name>" does not exist` | You, or the group you named, are not on the readers list. Redeploy with `--readers`, or ask an operator. |
| `sslrootcert=system` is not understood | psql is older than 16; install a newer one. |
| `WARNING: psql major version 16, server major version 18. Some psql features might not work.` | psql is older than the server, which runs PostgreSQL 18. SQL queries work; backslash commands such as `\d` may fail. Install psql 18 or later. |

## Related

- [Database architecture](../architecture/database.md)
- [Deploy to Azure](azure.md)
- [Run locally with Docker Compose](docker-compose.md)
- [Troubleshooting](troubleshooting.md)
