# 0002: Dev container topology

- **Status:** Accepted
- **Date:** 2026-12-02
- **Affected scope:** Spec 1 D2, D5; Spec 2 A0, LOC-01, LOC-03, TST-09, K8S-03

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Decision drivers](#decision-drivers)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

Breaking B needs a reproducible build environment for contributors and for Claude Code, a way to try the application locally, and Kubernetes tests. Claude Code runs Bash commands in a sandbox: on Linux and Windows Subsystem for Linux (WSL2) each sandboxed command gets its own network namespace with no connection to the network (Claude Code sandboxing documentation, retrieved 2026-12-02), so its `localhost` is private to that command. Where do Docker, the application's database and the tests run, and what may the dev container hold?

## Decision drivers

- No host credentials, database credentials or Docker access inside the environment where an agent writes code
- Tests that agents run inside the sandbox must reach their database
- One way to try the application, and one way to build it
- The Claude Code sandbox must still be able to run in the container (Spec 2 A0 probes it)

## Considered options

1. A single-image dev container with no Docker; the application and its database run in host Docker Compose; tests start a disposable database inside the same command
2. A Compose-based dev container that joins the application's Compose project
3. A dev container with Docker-in-Docker or the host Docker socket

## Decision outcome

Chosen option 1.

**Three local workflows**

| Workflow | Where | How |
| --- | --- | --- |
| Try Breaking B | Host | `docker compose up` ([Spec 2 LOC-01](../../specs/02-application/spec.md#226-local-evaluation)), ports published on `127.0.0.1` only |
| Build it | Dev container | Reopen in Container; Claude Code and the toolchain run here |
| Kubernetes tests | Host | Host scripts with `kind` (Spec 1 D5, then `scripts/dev/host-test.sh` in Spec 2 K8S-03) |

**The host owns Docker.** The dev container is one image built from `.devcontainer/Dockerfile`: unprivileged, with no Docker socket, no Docker-in-Docker, no host credential mounts (`~/.azure`, `~/.ssh`, `~/.kube`, Docker or `gh` configuration) and no database credentials. It does not join a Compose project. `scripts/dev/post-create.sh` checks that none of these reached the container. `sandbox.enableWeakerNestedSandbox` stays off; turning it on needs its own architecture decision record (ADR).

**No host Git credentials, scoped to this project.** Commits are made in the container and pushed from the host, so the container needs only the repository's local `user.name` and `user.email`. The Dev Containers settings that stop credential and agent forwarding are machine-wide user settings, so the container neutralizes them instead: `containerEnv` sets `GIT_CONFIG_GLOBAL=/dev/null` and `GIT_CONFIG_NOSYSTEM=1` (git ignores a copied `.gitconfig` and injected credential helpers), `remoteEnv` clears `SSH_AUTH_SOCK`, and `devcontainer.json` turns off the editor's Git credential sharing in the container only, so the host can push through VS Code. Spec 2 A0 checks the attached session ([open items](../open-items.md#manual-steps)). These measures do not stop the relay Visual Studio Code (VS Code) 1.149 starts for its own agent processes; on 2026-12-08 the maintainer accepted it as a warning ([development guide](../development.md#vs-code-agent-host-forwarding)).

**Disposable test databases.** A sandboxed command cannot reach the Compose database or a server another command started, so `scripts/dev/with-test-db.sh <command>` starts PostgreSQL with pgvector inside the same command: a fresh data directory under `$TMPDIR`, listening only on `127.0.0.1` on a free port, Unix sockets disabled, trust authentication on that loopback (no credential exists), `CREATE EXTENSION vector`, then the command, then removal of the instance and its files on success, failure or interruption. The command receives `PGHOST`, `PGPORT`, `PGUSER`, `PGDATABASE`, `TEST_DATABASE_URL` (a `postgresql://` Uniform Resource Locator) and `TEST_DATABASE_CONNECTION_STRING` (Npgsql form). Integration tests (Spec 2 TST-09) and continuous integration (CI) use it; browser use goes through host Compose.

**Versions.** PostgreSQL 18 with pgvector 0.8.7: 18 is the newest major generally available on Azure Database for PostgreSQL Flexible Server, and Azure supports pgvector 0.8.7 on it (Microsoft Learn, retrieved 2026-12-02). Both come from the PostgreSQL Global Development Group (PGDG) apt repository, whose signing key the Dockerfile checks by fingerprint.

**Codespaces** is not supported in this version. The later try-it path: a Codespaces configuration with `runServices` that starts published images (no build in the Codespace), a warning to keep forwarded ports private, and tests run in a real Codespace before support is claimed.

### Consequences

- Good: an agent in the container cannot reach Docker or the Compose database, no host credential is mounted, and host Git configuration and credentials are ignored (except by VS Code's agent host, above), all scoped to this project (no machine-wide user settings).
- Good: tests are hermetic; parallel runs get separate instances and ports.
- Good: one image to build and pin; no Compose coupling between building and trying.
- Bad: each test command pays the database start-up cost (initdb and start).
- Bad: Kubernetes tests and `docker compose` cannot run from the container; the maintainer runs them on the host.
- Neutral: the container carries PostgreSQL server binaries used only by the test runner.
- Bad: in the Spec 1 D5 probe, bubblewrap could not create a namespace in the container, which runs under Docker's default seccomp filter with no added capabilities, so the sandbox driver is not yet met. The container's security settings were not loosened; [ADR 0003](0003-container-without-bash-sandbox.md) records the maintainer's decision: no Bash sandbox in the container.

## Related

- [Spec 1 D2](../../specs/01-dev-environment/spec.md#d2-dev-container)
- [ADR 0001: Shared guard scripts](0001-shared-guard-scripts.md)
- [Development guide](../development.md)
