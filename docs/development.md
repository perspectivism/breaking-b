# Development

How to set up, build and test Breaking B. Spec 1 milestone D5 completes this page.

## Contents

- [Dev container](#dev-container)
- [Model Context Protocol servers](#model-context-protocol-servers)
- [Guards](#guards)
- [Related](#related)

## Dev container

The dev container is a single-image tooling environment for building Breaking B: unprivileged, with no Docker, no host credentials and no database credentials. The application and its database run in Docker Compose on the host. Git in the container reads only the repository's own configuration, so host Git settings and credential helpers never apply there; you push from the host. Architecture decision record (ADR) [0002](adr/0002-dev-container-topology.md) records the topology. D5 completes this section.

### Host requirements

- Docker with at least 4 central processing units (CPUs) and 8 gigabytes (GB) of memory for the Compose stack; 16 GB recommended when the host also runs `kind`. These values are provisional, to be replaced with values measured by the Spec 2 host test.
- Visual Studio Code (VS Code) 1.121 or later, which previews Mermaid diagrams without an extension, with the Dev Containers extension.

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
| PostgreSQL server and `psql`, pgvector | 18, 0.8.7 | PGDG repository |
| `jq`, `gawk`, `busybox`, `mawk`, `bubblewrap`, `socat` | Ubuntu 24.04 packages | Dockerfile |
| Claude Code | latest at build time | `claude-code` feature 1.0.5 (it has no version option; Claude Code updates itself) |

Feature versions are also locked by digest in `.devcontainer/devcontainer-lock.json`, which the Dev Containers CLI writes and updates. `kind` runs on the host, not in the container.

### Extensions

| Set | Where it is listed | Extensions |
| --- | --- | --- |
| Core: installed in the container on every start | `customizations.vscode.extensions` in `.devcontainer/devcontainer.json` | Angular, ESLint, EditorConfig, Prettier, GitHub Actions, Bicep, C#, Playwright, YAML Ain't Markup Language (YAML) |
| Host only: never in the container | `.vscode/extensions.json` | Container Tools, PostgreSQL, Dev Containers, Windows Subsystem for Linux (WSL) |
| Optional: install by choice | `.vscode/extensions.json` | Claude Code, Azure Developer CLI, Azure Resources, C# Dev Kit, Azure Kubernetes Service (AKS), Kubernetes, Foundry Toolkit, Codex |

Each extension has one home. Host-only extensions stay on the host because Docker and the Compose database live there. The dev container features would also add Azure CLI Tools and the Azure Tools pack; `devcontainer.json` opts out of both with a leading `-`. The `claude-code` feature adds the Claude Code extension in the container.

C# Dev Kit is optional because of its license: it uses the Visual Studio Community license model, free for individuals, academic and open-source work and commercial teams of up to five developers; larger organizations need a Visual Studio Professional or Enterprise subscription ([C# Dev Kit frequently asked questions](https://code.visualstudio.com/docs/csharp/cs-dev-kit-faq), retrieved 2026-12-02). The build needs only the .NET SDK (`dotnet build`, `dotnet test`).

### Disposable test databases

Claude Code's Bash sandbox runs each command in its own network namespace, so a sandboxed test cannot reach the Compose database or a server started by another command. `scripts/dev/with-test-db.sh <command>` starts PostgreSQL with pgvector inside the same command, on `127.0.0.1` with trust authentication, runs the command with `PGHOST`, `PGPORT`, `PGUSER`, `PGDATABASE`, `TEST_DATABASE_URL` and `TEST_DATABASE_CONNECTION_STRING` set, and removes the instance afterwards:

```bash
scripts/dev/with-test-db.sh psql -c 'SELECT extversion FROM pg_extension WHERE extname = $$vector$$'
```

## Model Context Protocol servers

The repository's `.mcp.json` adds one Model Context Protocol (MCP) server for Claude Code: the Microsoft Learn MCP server (`https://learn.microsoft.com/api/mcp`, Streamable Hypertext Transfer Protocol (HTTP), no sign-in). Agents use it to check current Azure, .NET, Azure Kubernetes Service (AKS), Bicep and Foundry details instead of relying on memory. Claude Code asks for approval when an interactive session starts, before it uses a project server; approve it then, and check with `/mcp` that it shows as connected (see [open items](open-items.md#manual-steps)).

No server that needs Azure credentials is configured in the repository. For the deployment phase, add the Azure MCP server for yourself only, at local scope (stored in your own Claude Code configuration, not in `.mcp.json`), after you have signed in with `az login`:

```bash
claude mcp add azure -- npx -y @azure/mcp@<version> server start
```

Pin a stable release from the `@azure/mcp` npm release list in place of `<version>` (the Azure documentation shows only `@latest`); `claude mcp add` writes to local scope by default. The `ask` rules for `az` commands in `.claude/settings.json` do not cover MCP tool calls, so an added Azure MCP server can change resources without those prompts; keep it only for the deployment session. Remove it with `claude mcp remove azure` when the deployment work is done. Agents never run `az login`.

## Guards

Completed in D5. Until then, see the headers of the scripts in `scripts/guards/` and run `scripts/guards/test-guards.sh`.

`.claude/settings.json` and `.claude/hooks/guard-bash.js` were verified against the Claude Code 2.1.334 documentation (settings, permissions, hooks and sandboxing) on 2026-12-02. [ADR 0001](adr/0001-shared-guard-scripts.md) describes how the guards read staged content.

### Continuous integration

The workflows in `.github/workflows/` run the same scripts as the hooks. They run on GitHub only after the maintainer pushes; until then, run the same commands locally. Every action is pinned to a full commit hash with a version comment, and every job gets read-only repository access.

| Workflow | Runs on | Checks |
| --- | --- | --- |
| `guards.yml` | push, pull request | Every commit the push or pull request introduces: forbidden files, Current Procedural Terminology (CPT) content, personal information, commit messages and gitleaks (`scripts/ci/scan-commits.sh`); the host-run configuration; `shellcheck` on all scripts and hooks; `scripts/guards/test-guards.sh` and `scripts/ci/test-select-commits.sh` |
| `docs.yml` | push, pull request | Relative links and anchors in all Markdown (lychee, offline); renders every Mermaid block with mermaid-cli |
| `docs-external-links.yml` | weekly, manual | External links (lychee with network access); a failure is reported in that run and blocks nothing |

`.github/dependabot.yml` opens weekly, grouped updates for the actions and the dev container features.

`scripts/ci/select-commits.sh` chooses the commits: for a pull request, those not reachable from its base; for a push, those after the previous tip. When the previous tip is unknown (a new branch, or a force push whose old tip is gone), it takes every commit not reachable from the default branch, and for the default branch itself every commit reachable from the pushed tip. Each commit is checked against its first parent, so material added in one commit and removed in a later one is still found. The secret scan for each commit uses that commit's `.gitleaks.toml`.

The tools run from the images pinned in `scripts/dev/run-tool.sh`; CI sets `RUN_TOOL_IMAGE=1` so the runner's own versions are never used. To run the checks locally from the repository root:

```bash
# Per-commit checks, for example every commit on the current branch
scripts/ci/scan-commits.sh $(git rev-list --reverse HEAD)
scripts/ci/test-select-commits.sh
scripts/guards/check-host-config.sh
# Links and anchors, and Mermaid (repeat for each file with a diagram)
scripts/dev/run-tool.sh lychee --offline --include-fragments --no-progress --config lychee.toml -- <Markdown files>
scripts/dev/run-tool.sh mmdc -i README.md -o /tmp/README.md
```

`lychee.toml` excludes only the `planned-docs` list: documents Spec 2 creates that `README.md` already links to. Spec 2 removes each entry when it creates the document, and the list is empty at its milestone F1.

## Related

- [AGENTS.md](../AGENTS.md)
- [Open items](open-items.md)
- [Spec 1: dev environment](../specs/01-dev-environment/spec.md)
