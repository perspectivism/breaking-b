# Run locally with Docker Compose

Breaking B on your own machine, to try it or to use it in a browser while developing (LOC-01). Everything runs on your Docker; nothing is created in Azure.

Abbreviations: artificial intelligence (AI).

## Contents

- [Prerequisites](#prerequisites)
- [Steps](#steps)
- [What you get](#what-you-get)
- [Local credentials](#local-credentials)
- [AI features](#ai-features)
- [Remove it](#remove-it)
- [Troubleshooting](#troubleshooting)
- [Related](#related)

## Prerequisites

- Docker with Compose 2.24 or later, with at least 4 central processing units (CPUs) and 8 gigabytes (GB) of memory for Docker (provisional values; [development](../development.md)).
- A clone of the repository.
- Free ports 8080, 3000 and 5432 on `127.0.0.1`, or other ports set in `.env` (below).

## Steps

1. In the repository folder, run:

   ```bash
   docker compose up --build
   ```

2. Open the app at <http://127.0.0.1:8080/>, or the port set in `.env` (below). The `urls` service prints every address early in the startup output, where other services soon bury it; `docker compose logs urls` shows them again.
3. Finish [first-run setup](first-run.md). You are signed in as the one local person, with the Admin and User roles (development sign-in, IAM-07).
4. Watch the first data load on the **Status** page. It downloads the public Centers for Medicare & Medicaid Services (CMS) files and takes several minutes.

To use other ports, put any of these in `.env` beside `compose.yaml`: `BREAKINGB_APP_PORT`, `BREAKINGB_GRAFANA_PORT`, `BREAKINGB_POSTGRES_PORT`.

## What you get

| Service | What it does | Address |
| --- | --- | --- |
| `app` | Web app, Representational State Transfer (REST) application programming interface (API) and Model Context Protocol (MCP) server | <http://127.0.0.1:8080/>, API docs at `/openapi`, MCP at `/mcp` |
| `jobs` | Prices bulk jobs as they are queued | None |
| `ingest` | Loads public data on the first start, checks hourly for what is due, carries out data requests within seconds, and gets search by meaning ready once AI is on | None |
| `postgres` | PostgreSQL 18 with pgvector | `127.0.0.1:5432`, database `breakingb` ([database access](database-access.md#local)) |
| `prometheus` | Receives every unit's metrics; not published | None |
| `grafana` | The chart's dashboards; anyone who can reach `127.0.0.1` may view | <http://127.0.0.1:3000/grafana/> |
| `credentials`, `migrate`, `urls` | One-shot: passwords, schema and logins, the address list | None |

Every published port listens on `127.0.0.1` only. The database and Prometheus sit on internal networks that only the services using them join. PostgreSQL and Grafana each publish their port from a network of their own, so neither can reach the other.

Development sign-in signs every request in without Microsoft Entra ID, so the app answers only at `localhost` or an IP address and refuses requests that other web pages send. To reach it by another name, set `Authentication__Development__Hosts__0` to that name on `app`. The app refuses to start with it in Production, and refuses password-file database authentication there too (LOC-03).

## Local credentials

The `credentials` service generates each password into its own Docker volume before PostgreSQL starts; services read them from files at run time (LOC-03). Passwords never pass through Compose variables, the repository, logs or the terminal.

| Volume | Credential | Read by |
| --- | --- | --- |
| `breaking-b_secrets-bootstrap` | PostgreSQL's superuser | `postgres`, `migrate` |
| `breaking-b_secrets-api` | The `breakingb_api` login | `app`, `migrate` |
| `breaking-b_secrets-worker` | The `breakingb_worker` login | `jobs`, `migrate` |
| `breaking-b_secrets-ingest` | The `breakingb_ingest` login | `ingest`, `migrate` |
| `breaking-b_secrets-reader` | The read-only `breakingb_reader` login | `migrate`; you, for [database access](database-access.md#local) |

A restart keeps every password. `migrate` sets each unit's login to the password in its volume on every start, so the app never uses the superuser.

**Reset one unit's password.** Stop the stack, remove that unit's volume, and start again; a new password is generated and set:

```bash
docker compose down
docker volume rm breaking-b_secrets-reader
docker compose up
```

**Start over.** This deletes the database, loaded data, jobs and every credential; public data loads again on start:

```bash
docker compose down --volumes
docker compose up --build
```

**Missing credentials volume.** If the database volume exists but `breaking-b_secrets-bootstrap` does not, `credentials` stops the start, because the superuser's password lives in both. Restore that volume from your backup, or start over as above.

## AI features

AI features are off until you connect a Microsoft Foundry resource. `scripts/ai-setup.sh` creates or reuses one, writes the `BREAKINGB_FOUNDRY_*` values into `.env`, and you sign in once in a browser; the sign-in is kept in the `breaking-b_foundry-sign-in` volume ([AI features](../ai-features.md)).

## Remove it

```bash
docker compose down --volumes
```

`--volumes` deletes the database and every credential. Without it, the data stays for the next start.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `port is already allocated` | Another program uses the port. Set another one in `.env` (above). |
| `credentials` exits with "the database volume exists, but its credentials volume is missing" | See [missing credentials volume](#local-credentials). |
| The app answers `503` with "Setup is not finished" | Finish [first-run setup](first-run.md). |
| Prices are unavailable for every date | The first data load is still running or failed; see the **Status** page and `docker compose logs ingest`. |
| `migrate` fails to connect | PostgreSQL is still starting; `docker compose up` waits for its health check. If it keeps failing, see `docker compose logs postgres`. |

[Troubleshooting](troubleshooting.md) covers the other deployment paths.

## Related

- [Database access](database-access.md)
- [Deployment paths](README.md)
- [Development](../development.md)
- [First-run setup](first-run.md)
- [Helm and the host test](helm.md)
