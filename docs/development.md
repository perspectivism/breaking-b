# Development

How to set up, build and test Breaking B.

## Contents

- [Dev container](#dev-container)
- [Local workflows](#local-workflows)
- [Build, test and lint](#build-test-and-lint)
- [Disposable test databases](#disposable-test-databases)
- [Development sign-in](#development-sign-in)
- [Telemetry](#telemetry)
- [Kubernetes tests from the host](#kubernetes-tests-from-the-host)
- [Load test](#load-test)
- [Guards](#guards)
- [Commits and pushes](#commits-and-pushes)
- [Azure and Model Context Protocol servers](#azure-and-model-context-protocol-servers)
- [Bash sandbox](#bash-sandbox)
- [No Bash sandbox in the container](#no-bash-sandbox-in-the-container)
- [Claude Code in the extension or the terminal](#claude-code-in-the-extension-or-the-terminal)
- [Working outside the container](#working-outside-the-container)
- [Host-run files](#host-run-files)
- [Troubleshooting](#troubleshooting)
- [Related](#related)

## Dev container

The dev container is a single-image tooling environment for building Breaking B: unprivileged, with no Docker, no host credentials and no database credentials. The application and its database run in Docker Compose on the host. Git in the container reads only the repository's own configuration, so host Git settings and credential helpers do not apply there (one exception: [VS Code agent host forwarding](#vs-code-agent-host-forwarding)); you push from the host. Architecture decision record (ADR) [0002](adr/0002-dev-container-topology.md) records the topology.

Open the repository in Visual Studio Code (VS Code) and run **Dev Containers: Reopen in Container**. The first start runs `scripts/dev/post-create.sh`: it activates the git hooks, checks that no credentials are present and prints every tool version. The Claude Code and Codex configurations live in named volumes, so a container rebuild keeps your sign-ins; any command run in the container can read them.

### Host requirements

- Docker with at least 4 central processing units (CPUs) and 8 gigabytes (GB) of memory for the Compose stack; 16 GB recommended when the host also runs `kind`. These values are provisional, to be replaced with values measured by the Spec 2 host test.
- VS Code 1.121 or later, which previews Mermaid diagrams without an extension, with the Dev Containers extension.

### Tools

Pinned in `.devcontainer/Dockerfile` and `.devcontainer/devcontainer.json`. Downloads are verified by Secure Hash Algorithm (SHA)-256 checksum or, for the PostgreSQL Global Development Group (PGDG) repository, by its signing key's fingerprint.

| Tool | Version | Source |
| --- | --- | --- |
| Base image | `mcr.microsoft.com/devcontainers/base` 3.0.14 (Ubuntu 24.04), by digest | Dockerfile |
| .NET software development kit (SDK) | 10.0.404 | `dotnet` feature |
| Node.js long-term support (LTS), npm | 26.14.0 | `node` feature |
| Azure command-line interface (CLI) | 2.94.0 | `azure-cli` feature |
| Bicep | 0.49.2 | Dockerfile (the feature's download has no checksum); `AZURE_BICEP_USE_BINARY_FROM_PATH` points `az bicep` at it |
| Azure Developer CLI (`azd`) | 1.40.0 | `azd` feature |
| GitHub CLI (`gh`) | 2.106.0 | `github-cli` feature |
| `kubectl`, `helm`, `yq` | 1.37.3, 4.3.2, 4.54.3 | `scripts/dev/install-host-tools.sh` (the host and continuous integration (CI) pins) |
| gitleaks | 8.30.1 | `scripts/dev/install-gitleaks.sh` (the hook's pin) |
| `shellcheck`, `lychee`, `k6` | 0.11.0, 0.24.2, 2.4.0 | Dockerfile |
| PostgreSQL server and `psql`, pgvector | 18 (18.7 at the last build), 0.8.7 | PGDG repository |
| `bubblewrap`, `busybox`, `gawk`, `jq`, `mawk`, `poppler-utils`, `socat` | Ubuntu 24.04 packages | Dockerfile |
| mermaid-cli (`mmdc`) with Mermaid, Chrome for Testing headless shell | 12.0.0 with Mermaid 12.2.0, 156.0.8078.47 | Dockerfile: mermaid-cli from the lock file in `.devcontainer/mermaid-cli`, the same versions as the image `scripts/dev/run-tool.sh` and CI use; the browser by SHA-256 |
| Claude Code | latest at build time (2.1.335 on 2026-12-03) | `claude-code` feature 1.0.5 (it has no version option; Claude Code updates itself) |

Feature versions are also locked by digest in `.devcontainer/devcontainer-lock.json`, which the Dev Containers CLI writes and updates. `kind` runs on the host, not in the container.

### Extensions

| Set | Where it is listed | Extensions |
| --- | --- | --- |
| Core: installed in the container on every start | `customizations.vscode.extensions` in `.devcontainer/devcontainer.json` | Angular, ESLint, EditorConfig, Prettier, GitHub Actions, Bicep, C#, Playwright, Codex, YAML Ain't Markup Language (YAML) |
| Host only: never in the container | `.vscode/extensions.json` | Container Tools, PostgreSQL, Dev Containers, WSL |
| Optional: install by choice | `.vscode/extensions.json` | Claude Code, Azure Developer CLI, Azure Resources, C# Dev Kit, Azure Kubernetes Service (AKS), Kubernetes, Foundry Toolkit |

Each extension has one home. Host-only extensions stay on the host because Docker and the Compose database live there. The dev container features would also add Azure CLI Tools and the Azure Tools pack; `devcontainer.json` opts out of both with a leading `-`. The `claude-code` feature adds the Claude Code extension in the container.

C# Dev Kit is optional because of its license: it uses the Visual Studio Community license model, free for individuals, academic and open-source work and commercial teams of up to five developers; larger organizations need a Visual Studio Professional or Enterprise subscription ([C# Dev Kit frequently asked questions](https://code.visualstudio.com/docs/csharp/cs-dev-kit-faq), retrieved 2026-12-02). The build needs only the .NET SDK (`dotnet build`, `dotnet test`).

### GPG agent forwarding

The Dev Containers extension can forward your GNU Privacy Guard (GPG) agent into the container. The project does not use it, and no setting in the repository can turn it off. If you have no GPG keys, ignore it. If you do, a command in the container could ask the agent to sign or decrypt with them, though not copy them. On WSL, you can stop that by setting `dev.containers.forwardWSLServices` to `false` in your VS Code user settings; it applies to all your dev containers and also stops Secure Shell (SSH) agent and graphical app forwarding from WSL.

### VS Code agent host forwarding

VS Code 1.149 starts an agent host in the container, with a relay that can pass your SSH agent, Git credentials and GPG agent to VS Code's own agent processes (observed in the container and read in the VS Code source, 2026-12-08). The repository's Git isolation does not stop it. According to the source, editor windows supply no credentials to the relay; a session in VS Code's Agents window does, by default ([VS Code documentation](https://code.visualstudio.com/docs/agents/run/dev-containers), retrieved 2026-12-08).

**Do not connect the Agents window to this container during an unattended run:** any command in the container could then use your credentials through the relay. To rule that out, set `chat.agentHost.devContainer.credentialForwarding.enabled` to `false` in your VS Code user settings; it applies to all your dev containers.

### Attached-session check

Spec 2 A0, checked on 2026-12-08 in the coding agent's shell. Integrated terminals were not tested separately; `.devcontainer/devcontainer.json` turns off the editor's Git authentication there (applied by hand to the container running at the time; a rebuild applies it automatically), and its `remoteEnv` clears the SSH agent variable.

| Check | Result |
| --- | --- |
| Bash sandbox | Off by decision ([ADR 0003](adr/0003-container-without-bash-sandbox.md)) |
| Disposable test database starts, answers a query and cleans up | Pass |
| No host-backed Git credential helper for GitHub | Pass |
| No editor askpass authentication | Pass |
| No SSH agent | Pass |
| Git identity from the repository's local configuration | Pass |
| GPG agent | Warning: forwarded |
| VS Code agent host relay | Warning: running, accepted by the maintainer |

## Local workflows

| Workflow | Where it runs | What it is for |
| --- | --- | --- |
| Try Breaking B: `docker compose up` | A terminal on the host | The app, workers, PostgreSQL, Prometheus and Grafana in Docker Compose (Spec 2), for trying Breaking B and for browser use while developing |
| Build and test | The dev container | Code, unit and integration tests (with [disposable test databases](#disposable-test-databases)), linting, docs checks and commits |
| Kubernetes tests | A terminal on the host | The `kind` cluster and the host test (Spec 2), with the tools from `scripts/dev/install-host-tools.sh` |

Only the host runs Docker. The dev container has no Docker socket and no Docker CLI: access to the host's Docker is equivalent to root on the host, which would undo the container's isolation and the Claude Code sandbox inside it. Commands that need Docker therefore run on the host, where you see and approve them.

Local Uniform Resource Locators (URLs): `docker compose up` will print the app, application programming interface (API) docs, Grafana and PostgreSQL addresses when it starts. Every port is published on `127.0.0.1` only; `scripts/guards/check-host-config.sh` rejects a port published on all interfaces. `compose.yaml` so far holds only the app, at `http://127.0.0.1:8080`.

## Build, test and lint

Run from the repository root in the dev container. CI runs the same targets, with the PostgreSQL version and browser the container pins (`scripts/build/install-postgresql.sh`, `scripts/build/install-browser.sh`).

| Command | Does |
| --- | --- |
| `make setup` | Installs the locked NuGet and npm packages, without running npm install scripts |
| `make build` | Builds the .NET solution, with warnings as errors, and the web app |
| `make test` | Runs the .NET tests, with a [disposable database](#disposable-test-databases), and the web and build-script tests. The browser tests in `tests/BreakingB.Web.Tests` drive the web app's production build, served by the API with synthetic data, in the container's Chrome for Testing headless shell (`BREAKINGB_BROWSER` names another), with axe accessibility checks. It also runs the script tests: `scripts/test-ai-setup.sh`, `scripts/test-compose-credentials.sh`, `scripts/test-deploy.sh` (`deploy.sh`, `teardown.sh` and `db-connect.sh` against a fake Azure CLI) and `scripts/test-rate-limit.sh` (one identity's limit across three API processes, SCL-11) |
| `make budgets` | After `make build`, measures the [performance budgets](#performance-budgets), with nothing else running |
| `make lint` | Checks `dotnet format`, ESLint (`ng lint`), Stylelint, Prettier, generated docs, the requirement IDs in tests, the [screenshot manifest](#screenshots), and that the Representational State Transfer (REST) and Model Context Protocol (MCP) contracts are backward compatible with the last release (API-05) |
| `make format` | Fixes what those tools can fix |
| `make docs` | After `make build`, regenerates generated docs: the [accuracy report](accuracy.md), [decision record index](adr/README.md), [glossary](glossary.md), [dataset inventory](reference/dataset-inventory.md), [reason codes](reference/reason-codes.md), [rule coverage](reference/rule-coverage.md), the [REST API](reference/api.md) and [MCP tools](reference/mcp-tools.md) references with their contract files and executed examples, and [database schema](reference/database-schema.md) with its [diagram](architecture/database.md#tables), the web app's REST types (`src/web/src/app/api/contract.ts`), and its copy of the input field shapes (`src/web/src/app/core/input-shapes.ts`) from `data/rules/input-shapes.json`, which the server embeds |
| `make screenshots` | After `make build`, rewrites the [documentation screenshots](#screenshots); `npm --prefix src/web run screenshots` builds first |
| `make licenses` | Checks [dependency licenses](#dependency-licenses), after `make setup` and `make build` |
| `make infra` | Checks the Helm chart (`helm lint`, renderings for install and upgrade with each size preset, the host-configuration guard, the connection budget), the Flux manifests, and the Bicep templates (build and lint, warnings fail; required settings) |
| `make check` | Build, test, budgets, lint, licenses and infra |

Styles take colors, sizes and spacing from the design tokens in `src/web/src/tokens.scss`; Stylelint rejects literal values elsewhere, and `scripts/build/contrast.test.mjs` checks the token colors for Web Content Accessibility Guidelines (WCAG) 2.2 AA contrast in both themes. Development builds (`npm --prefix src/web start`) add the style guide at `/style-guide`. Prettier leaves `specs/`, `AGENTS.md`, `CLAUDE.md`, `.claude/`, `.devcontainer/` and generated docs alone.

To add a NuGet package, put its version in `Directory.Packages.props`, reference it without a version, run `dotnet restore`, and commit the changed `packages.lock.json` files.

### Synthetic claim files

Bulk tests never use real protected health information (PHI). `tests/BreakingB.Api.Tests/Synthetic837.cs` builds every 837 professional (837P) file from scratch, from the rules [Bulk pricing and EDI](bulk-and-edi.md#field-rules) cites, and nothing is copied from a guide, vendor or example file (EDI-05). Names are fictional and labeled synthetic, member IDs start with `TEST`, and the provider number fails the National Provider Identifier (NPI) check digit, the Luhn formula over the prefix 80840 ([Centers for Medicare & Medicaid Services (CMS)](https://www.cms.gov/regulations-and-guidance/administrative-simplification/nationalprovidentstand/downloads/npicheckdigit.pdf)), so it is no one's; `BulkReaderTests` checks it. Every service line uses a Healthcare Common Procedure Coding System (HCPCS) Level II code. Comma-separated values (CSV) fixtures follow the same rules.

### Performance budgets

`tests/BreakingB.Web.Tests/BudgetTests.cs` checks the budgets in [Design values](specification/non-functional-requirements.md#design-values) (DSN-04) in `make budgets`, which CI runs after the other tests so that nothing else uses the CPU it measures. `scripts/build/lighthouse.mjs` runs Lighthouse three times on the worksheet, with its default phone emulation and simulated slow network and CPU, and the median run must score at least 90 for performance and 100 for accessibility, with Largest Contentful Paint at most 2.5 seconds and Cumulative Layout Shift at most 0.1. A scripted estimate, with the CPU slowed four times, must keep its slowest interaction (its Interaction to Next Paint) within 200 milliseconds and its layout shift within 0.1. These are lab measurements on the machine that runs the tests, not field data. A failure names the metrics, the largest element, what moved and the possible savings. `tests/BreakingB.Api.Tests/UploadLimitTests.cs` also streams a synthetic 837P file with the most claims and close to the most bytes an upload may hold: the reader's live memory must stay flat, and the upload must be read and stored within a quarter of the time after which cleanup takes an upload as stopped. A page of results from a job of that size must come back within the 300-millisecond search target ([Limits](bulk-and-edi.md#limits), EDI-10, BULK-11).

### Screenshots

The images in `docs/screenshots` are generated, never captured by hand. `tests/BreakingB.Web.Tests/ScreenshotTests.cs` takes each one in a set state on synthetic data with HCPCS Level II codes only, at a fixed viewport, in the light theme, with the Liberation fonts the container and CI install, on 2026-05-01 by the browser clock. In `make test` it compares each with the committed copy and fails when more than 0.1 percent of the pixels differ; after a deliberate UI change, run `npm --prefix src/web run screenshots`, look at every changed image, and commit them with the change. `docs/screenshots/manifest.yaml` lists each image's page, state, viewport, theme, alt text and the docs that show it; `make lint` checks it both ways: every listed image exists and appears with its alt text in each doc named, and every image in the folder or shown by a doc is listed. Add a screenshot only where a doc needs one.

### Dependency licenses

Every NuGet and npm package the application ships, direct or transitive, must be available under 0BSD, Apache-2.0, BSD-2-Clause, BSD-3-Clause, ISC, MIT or PostgreSQL. `scripts/build/check-licenses.mjs` reads the lock files, the NuGet package metadata and the license file Angular writes for the code it bundles; a missing or unknown license fails. An exception needs the maintainer's approval and a decision record. Test and build tools are not checked, because they are not shipped.

## Disposable test databases

Claude Code's Bash sandbox runs each command in its own network namespace, so a sandboxed test cannot reach the Compose database on the host or a server started by another command. `scripts/dev/with-test-db.sh <command>` starts PostgreSQL with pgvector inside the same command, on `127.0.0.1` with trust authentication and no Unix socket, runs the command with `PGHOST`, `PGPORT`, `PGUSER`, `PGDATABASE`, `TEST_DATABASE_URL` and `TEST_DATABASE_CONNECTION_STRING` set, and removes the instance and its files afterwards, also when the command fails (its exit code is passed through):

```bash
scripts/dev/with-test-db.sh psql -c 'SELECT extversion FROM pg_extension WHERE extname = $$vector$$'
```

## Development sign-in

Without Microsoft Entra ID, for Docker Compose and the dev container, `Authentication:Mode` set to `Development` signs every request in as `Authentication:Development:Identity` with the roles in `Authentication:Development:Roles` (by default one User). A request can act as someone else with the `X-Development-Identity` and `X-Development-Roles` headers, which the API tests use. With any other mode, every request is signed out. The API refuses to start in Production with development sign-in on (IAM-07).

With `Authentication:Mode` set to `Entra`, the API checks Microsoft Entra ID tokens ([ADR 0011](adr/0011-sign-in.md)). Its settings:

| Setting | Holds |
| --- | --- |
| `Authentication:Entra:ClientId` | The application's client ID, also its tokens' audience; required |
| `Authentication:Entra:Instance` | The sign-in authority, `https://login.microsoftonline.com/` by default |
| `Authentication:Entra:RestClientIds` | Client IDs of people's own REST programs allowed besides the web app |
| `Authentication:Entra:TenantId` | The tenant ID; required |
| `Authentication:Entra:WebClientId` | The web app's client ID, the only client that may administer; the application's by default |
| `Authentication:Entra:WebScope` | The scope the web app asks for, `api://<ClientId>/app.access` by default |
| `Mcp:Resource` | The public `https` address MCP sign-in metadata names; required in Production |
| `Status:GrafanaUrl` | The Grafana `https` address the Admin status page links to; optional |

Reading role holders for the Roles page and the no-Admin warning uses the pod's workload identity, so it works only in AKS. The worker's `Notifications__AppUrl` environment variable, an `https` address, is where webhook notices link.

## Telemetry

Nothing is exported unless an endpoint is set, so local runs and tests keep telemetry in the process ([ADR 0030](adr/0030-telemetry-transport.md)). Settings, as configuration keys or environment variables:

| Setting | Holds |
| --- | --- |
| `Notifications:AppUrl` | The web app's public `https` address: alert links, and the certificate `api` checks every hour |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | The OpenTelemetry Protocol (OTLP) base address; metrics go to its `/v1/metrics` |
| `OTEL_EXPORTER_OTLP_METRICS_ENDPOINT` | The full metrics address, such as Prometheus's `http://<prometheus>:9090/api/v1/otlp/v1/metrics`; overrides the base |
| `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` | Where traces go; none are exported without it |
| `OTEL_METRIC_EXPORT_INTERVAL` | Milliseconds between metric exports; 15 seconds by default |
| `Prometheus:Url` | Prometheus's address, for the alerts `api` shows and sends; without it, none are read |

`TelemetryTests` in the API and ingestion suites checks that marked inputs and failure messages reach no log line, span or metric (OBS-07). `make lint` runs `scripts/build/check-observability.mjs`, which checks the alert rules, dashboards and `grafana.ini` in `deploy/helm/breaking-b/files/` against the metrics the code creates, the [alert table](specification/operations.md#alerts) and the [runbooks](runbooks/README.md).

## Kubernetes tests from the host

Run these in a terminal on the host, not through Claude Code: `kind` needs the host's Docker, and a command Claude Code runs in its sandbox cannot reach the Docker socket. Install the pinned tools once with `scripts/dev/install-host-tools.sh` (into `~/.local/bin`, no `sudo`). Use a unique cluster name and a temporary kubeconfig, so your own clusters and `~/.kube/config` stay untouched, and delete only a cluster this run created:

```bash
name="breakingb-check-$(date +%s)"
kcfg="$(mktemp)"
if kind create cluster --name "$name" --kubeconfig "$kcfg" --wait 120s; then
  kubectl --kubeconfig "$kcfg" get nodes
  kind delete cluster --name "$name" --kubeconfig "$kcfg"
fi
rm -f "$kcfg"
```

The [host test](deployment/helm.md#host-test), `scripts/dev/host-test.sh`, follows the same rules and also leaves your Compose stack and ports untouched.

## Load test

`scripts/dev/with-test-db.sh scripts/load-test.sh` runs the reference workload (SCL-10) on this machine: it loads the public CMS data into a disposable database, starts one API process, runs `tests/load/reference.js` with k6, and times a 10,000-line bulk job, then the same job with the worker held to one CPU. It takes about 20 minutes and writes `.tmp/load-test-result.json`. [Testing](specification/testing.md#load-tests) describes the workload; [scaling](architecture/scaling.md#load-test-results) records results.

## Guards

The git hooks in `.githooks/` are thin wrappers around the checks in `scripts/guards/`, which CI runs too ([ADR 0001](adr/0001-shared-guard-scripts.md)): forbidden files and raw CMS data files (`check-files.sh`), Current Procedural Terminology (CPT) content (`check-cpt.sh`; the shapes it checks are listed once, in the header of [`check-cpt.sh`](../scripts/guards/check-cpt.sh)), personal information and commit identity (`check-personal.sh`), commit messages (`check-commit-msg.sh`), host-run configuration (`check-host-config.sh`) and secrets (gitleaks, in the pre-commit hook). Each script's header describes what it blocks.

The guard tests check the guards themselves. Run them only after changing the hooks, the guard or CI scripts, `guard-bash.js` or the tools they use (such as gitleaks, `yq` or Helm); ordinary commits don't need them, because the hooks run on every commit. From the repository root:

```bash
scripts/guards/test-guards.sh
```

They build temporary repositories, run one suite per available awk (mawk, gawk and BusyBox in the container) at the same time, and need git, Node.js, `jq`, `yq`, `helm` and the pinned gitleaks, all present in the dev container. A full run took 2 minutes 37 seconds in the dev container (2026-12-07).

`.claude/settings.json` and `.claude/hooks/guard-bash.js` were verified against the Claude Code 2.1.334 documentation (settings, permissions, hooks and sandboxing) on 2026-12-02. `guard-bash.js` matches command text, so a command that merely mentions a hook bypass or a write to `.githooks/` is blocked; put such text in a file.

### Continuous integration

The workflows in `.github/workflows/` run the same scripts as the hooks. They run on GitHub only after the maintainer pushes; until then, run the same commands locally. Every action is pinned to a full commit hash with a version comment, and every job gets read-only repository access.

| Workflow | Runs on | Checks |
| --- | --- | --- |
| `guards.yml` | push, pull request; weekly and manual for the checks that don't need new commits | Every commit the push or pull request introduces: forbidden files, CPT content, personal information, commit messages and gitleaks (`scripts/ci/scan-commits.sh`); the host-run configuration; `shellcheck` on all scripts and hooks; `scripts/guards/test-guards.sh` and `scripts/ci/test-select-commits.sh`, on a push or pull request only when something they test or use changed |
| `ci.yml` | push, pull request | `make setup`, `build`, `test`, `budgets`, `lint` and `licenses` ([Build, test and lint](#build-test-and-lint)) |
| `docs.yml` | push, pull request | Relative links and anchors in all Markdown (lychee, offline); renders every Mermaid block with mermaid-cli, and rejects a Mermaid fence written other than ` ```mermaid `, which mermaid-cli would skip unchecked |
| `docs-external-links.yml` | weekly, manual | External links (lychee with network access); a failure is reported in that run and blocks nothing |

`.github/dependabot.yml` opens weekly, grouped updates for the actions and the dev container features.

`scripts/ci/select-commits.sh` chooses the commits: for a pull request, those not reachable from its base; for a push, those after the previous tip. When the previous tip is unknown (a new branch, or a force push whose old tip is gone), it takes every commit not reachable from the default branch, and for the default branch itself every commit reachable from the pushed tip. Each commit is checked against its first parent, so material added in one commit and removed in a later one is still found. The secret scan for each commit uses that commit's `.gitleaks.toml`.

The tools run from the images pinned in `scripts/dev/run-tool.sh` (natively in the dev container); CI sets `RUN_TOOL_IMAGE=1` so the runner's own versions are never used. To run the checks locally from the repository root:

```bash
# Per-commit checks, for example every commit on the current branch
scripts/ci/scan-commits.sh $(git rev-list --reverse HEAD)
scripts/ci/test-select-commits.sh
scripts/guards/check-host-config.sh  # on the host: it renders compose.yaml with Docker
# Links and anchors, and Mermaid (repeat for each file with a diagram; natively in the
# dev container, from the pinned images through Docker on the host)
scripts/dev/run-tool.sh lychee --offline --include-fragments --no-progress --config lychee.toml -- <Markdown files>
scripts/dev/run-tool.sh mmdc -i README.md -o /tmp/README.md
```

`lychee.toml` excludes only the `planned-docs` list: documents Spec 2 creates that `README.md` already links to. Spec 2 removes each entry when it creates the document, and the list is empty at its milestone F1.

## Commits and pushes

The agent commits locally, in the container, at each checkpoint; the hooks run there as for any commit. The maintainer pushes from the host: the container has no Git credentials, no credential helper applies there (except [VS Code agent host forwarding](#vs-code-agent-host-forwarding)), and agents never push or add remotes. In a clone where the maintainer enabled the opt-ins ([specs/README.md](../specs/README.md#step-by-step), step 1), the hooks require GitHub no-reply author and committer emails and reject artificial intelligence (AI) attribution.

Checkpoint commits are unsigned: the container has no signing key and no signing configuration. If a branch requires signed commits, sign them on the host when publishing, for example by rebasing the unpublished commits with signing turned on, before you push.

## Azure and Model Context Protocol servers

Build runs never sign in to Azure: agents never run `az login`, and autonomous runs build against fakes and recorded responses. Building, linting and `what-if` previews are fine when the maintainer has signed in; deploying, changing or deleting Azure resources needs the maintainer's explicit request in the current session.

The repository's `.mcp.json` adds one Model Context Protocol (MCP) server for Claude Code: the Microsoft Learn MCP server (`https://learn.microsoft.com/api/mcp`, Streamable Hypertext Transfer Protocol (HTTP), no sign-in). Agents use it to check current Azure, .NET, AKS, Bicep and Foundry details instead of relying on memory. Claude Code asks for approval when an interactive session starts, before it uses a project server; approve it then, and check with `/mcp` that it shows as connected (see [open items](open-items.md#manual-steps)). Before approval, `claude mcp list` shows it as pending approval.

No server that needs Azure credentials is configured in the repository. For the deployment phase, add the Azure MCP server for yourself only, at local scope (stored in your own Claude Code configuration, not in `.mcp.json`), after you have signed in with `az login`:

```bash
claude mcp add azure -- npx -y @azure/mcp@<version> server start
```

Pin a stable release from the `@azure/mcp` npm release list in place of `<version>` (the Azure documentation shows only `@latest`); `claude mcp add` writes to local scope by default. The `ask` rules for `az` commands in `.claude/settings.json` do not cover MCP tool calls, so an added Azure MCP server can change resources without those prompts; keep it only for the deployment session. Remove it with `claude mcp remove azure` when the deployment work is done.

## Bash sandbox

`.claude/settings.json` turns on Claude Code's Bash sandbox (bubblewrap and `socat` on Linux and WSL) on the host; it is [off in the dev container](#no-bash-sandbox-in-the-container). With it on, each Bash command, and every process it starts, runs with:

- writes limited to the project and temporary directories; Claude Code's own settings, `.claude/hooks/`, `.git/config` and `.git/hooks` stay read-only
- no reads of secret paths (keys, kubeconfigs, `.env` files, cloud credentials; the deny rules in `.claude/settings.json`)
- its own network namespace, with outbound traffic through Claude Code's filtering proxy, so it cannot reach servers on the host or started by other commands

Commands that need the host's Docker run outside the sandbox: the patterns in `sandbox.excludedCommands` (`docker`, the pinned Dev Containers CLI `npx --yes @devcontainers/cli@0.91.0` with `build`, `exec` or `up`, and `scripts/dev/run-tool.sh`). Matching `ask` rules make Claude Code ask before each one; approve only what you expect. A call leaves the sandbox only if every command in it matches; a redirect to a file, a `cd` or a command substitution keeps the whole call sandboxed, where Docker is unreachable. Other host tools that need Docker, such as `kind`, are not excluded; run them in your own terminal.

`allowUnsandboxedCommands` is off, so a command that fails in the sandbox is never retried outside it, and `autoAllowBashIfSandboxed` is off, so sandboxed commands still follow the permission mode and the `allow`, `ask` and `deny` rules. To see the sandbox's state and its effective paths, run `/sandbox` in a session.

### Guard-file lock

Since the Spec 1 hand-off, sandboxed commands cannot write the files that enforce the rules, and edits to them through Claude Code's file tools ask first: `sandbox.filesystem.denyWrite` and matching `Edit(/<path>)` ask rules in `.claude/settings.json` cover `.githooks/`, the five checkers in `scripts/guards/` (all but `test-guards.sh`, which stays editable), `scripts/dev/install-gitleaks.sh`, `install-host-tools.sh`, `run-tool.sh` and `post-create.sh`, `.devcontainer/devcontainer.json` (the last two set the hooks path and the container's Git isolation, and run outside the sandbox when the container is created; the Dockerfile stays editable), `.personal-info-allow`, `.gitleaks.toml`, `.github/workflows/guards.yml` and the two scripts it delegates to, `scripts/ci/select-commits.sh` and `scan-commits.sh`.

Probed on the host on 2026-12-03, with the sandbox active:

- Sandboxed writes failed for every locked file, for a new file in `.githooks/`, and for `.claude/hooks/guard-bash.js`, a new file in `.claude/hooks/`, `.claude/settings.json`, `.git/config` and a new file in `.git/hooks/`, which the sandbox protects by itself.
- Other new files in `.claude/` are writable. In that session `.claude/skills`, `.claude/agents` and `.claude/commands` were character devices (`/dev/null`) that the sandbox mounted over them, not folders, so they were not write-probed.
- A sandboxed commit in a temporary worktree succeeded, and the hook reported `gitleaks 8.30.1 (native)`. The worktree was a Claude Code session worktree under `.claude/worktrees/`, not one under the sandbox's temporary directory as Spec 1 D6 describes: sandboxed git cannot write `.git/worktrees` except for the session's own worktrees, so `git worktree add` fails there. It shared the repository's hooks setting and was removed afterwards.

The lock binds only sandboxed commands, so it does not cover Bash in the [dev container](#no-bash-sandbox-in-the-container). Commands that ran outside the sandbox during Spec 1, each approved when asked: `docker info`, `docker run` of a probe script against the built dev container image, `scripts/dev/run-tool.sh` (`shellcheck`, `lychee`, `mmdc`), and the pinned Dev Containers CLI (`build`, `up`, `exec`). An approved Docker run is outside the lock: it can write anything the host user can, so approving one is a separate trust decision.

To change a protected file later, approve Claude Code's edit prompt or edit the file yourself. Run checkouts, merges, rebases and stash pops that touch protected files in your own terminal; inside the sandbox they fail partway.

## No Bash sandbox in the container

The sandbox works on the host but not in the dev container: bubblewrap fails there with "No permissions to create new namespace", likely because of Docker's default seccomp filter, and Bash commands fail with it. The image therefore turns the sandbox off through Claude Code managed settings, in the container only ([ADR 0003](adr/0003-container-without-bash-sandbox.md)). Setting `failIfUnavailable: true` would not fix the cause.

In the container, Bash commands have no guard-file write locks, secret-path read blocks or network filter. The permission rules, `guard-bash.js`, the commit hooks and CI after a push remain, and the container has no passwordless `sudo`.

The repository is shared with the host, so a command in the container can change files that later run on your machine:

- **Before using git on the host,** check `.git/config` in an editor (`git diff` does not show it) and review changes to `.githooks/`, `.devcontainer/` and `scripts/`.
- **Start in Manual permission mode.** Before an unattended run, complete Spec 2 A0, including its Git credential checks, and do not connect VS Code's Agents window ([VS Code agent host forwarding](#vs-code-agent-host-forwarding)).

## Claude Code in the extension or the terminal

Claude Code runs the same way in the VS Code extension and in a terminal inside the container (`claude`). Sign in inside the container; the sign-in is stored in the container's configuration volume.

- **Permission modes:** `default` (Manual: asks before edits and commands), `acceptEdits`, `plan`, `auto` (background safety checks instead of prompts), `dontAsk` (denies anything not pre-approved) and `bypassPermissions` (no checks; not for this project). Switch with Shift+Tab in the CLI or the mode indicator in the extension. Deny rules block in every mode.
- **`/sandbox`:** shows whether the sandbox runs and which paths it protects.
- **`/mcp`:** approves and checks MCP servers; the Microsoft Learn server should show as connected.
- **Resuming:** `claude --continue` resumes the most recent session in the current directory, `claude --resume` lists sessions to choose from, and `/resume` does the same inside a session. A spec run also resumes from its `progress.md` when you paste the starter prompt again.

## Working outside the container

Contributors who work entirely inside the dev container need nothing else. Working on the host directly needs:

- the core extensions listed in `.devcontainer/devcontainer.json`
- the pinned gitleaks from `scripts/dev/install-gitleaks.sh`, which checks the version it installs: the commit hook requires that exact version
- `bubblewrap` and `socat`, only for Claude Code's sandbox on Linux or WSL
- the host tools from `scripts/dev/install-host-tools.sh` for the [Kubernetes tests](#kubernetes-tests-from-the-host)
- `git config core.hooksPath .githooks`, once per clone, so the hooks run

## Host-run files

The dev container configuration, `compose.yaml`, Dockerfiles, host scripts and the `kind` configuration run on the maintainer's machine, outside every sandbox, with the host's Docker. `scripts/guards/check-host-config.sh` checks the configuration in the hook and in CI (no privileged containers, no Docker socket, no host paths outside the repository, ports on `127.0.0.1` only); the maintainer reviews host scripts and Dockerfiles before running them. The Kubernetes host test leaves the maintainer's Compose stack, ports and kubeconfig untouched.

## Troubleshooting

- **Slow or broken file access on Windows:** keep the repository on the WSL filesystem (for example `/home/<you>/projects/`), not under `/mnt/c/`. Files under `/mnt/` are slow in containers and lose Linux permissions, such as the hooks' executable bit.
- **Out of memory:** raise Docker's memory limit (Docker Desktop resources, or the WSL memory limit) to at least the [host requirements](#host-requirements).
- **Line endings:** `.gitattributes` and `.editorconfig` keep files at line feed (LF), except Windows-native scripts. A script with carriage returns fails to run; check `git ls-files --eol <file>` and renormalize with `git add --renormalize <file>`.
- **Diagrams:** preview Mermaid with **Markdown: Open Preview**, built into VS Code 1.121 and later. If diagrams do not render, disable other Mermaid extensions for this workspace.

## Related

- [AGENTS.md](../AGENTS.md)
- [ADR 0001: shared guard scripts](adr/0001-shared-guard-scripts.md)
- [ADR 0002: dev container topology](adr/0002-dev-container-topology.md)
- [ADR 0003: no Bash sandbox inside the dev container](adr/0003-container-without-bash-sandbox.md)
- [Open items](open-items.md)
- [Spec 1: dev environment](../specs/01-dev-environment/spec.md)
