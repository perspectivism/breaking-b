# Spec 1: Development environment

Build the repository foundation and a dev container that every later step, continuous integration (CI) job and contributor uses. This spec runs on the maintainer's machine (Windows Subsystem for Linux (WSL) Ubuntu, Linux or macOS) and ends with a hand-off into the container.

## Contents

- [1. Goal and scope](#1-goal-and-scope)
- [2. Operating rules for this run](#2-operating-rules-for-this-run)
- [3. Milestones](#3-milestones)
  - [D0 Preflight and resume](#d0-preflight-and-resume)
  - [D1 Repository and guards](#d1-repository-and-guards)
  - [D2 Dev container](#d2-dev-container)
  - [D3 Agent and editor tooling](#d3-agent-and-editor-tooling)
  - [D4 Guard CI](#d4-guard-ci)
  - [D5 Validate the container end to end](#d5-validate-the-container-end-to-end)
  - [D6 Hand-off](#d6-hand-off)
- [4. Gate (applies to every milestone from D1)](#4-gate-applies-to-every-milestone-from-d1)
- [5. progress.md format](#5-progressmd-format)
- [Related](#related)

## 1. Goal and scope

**Goal:** a reproducible development environment with security and licensing guards active from the first commit.

**In scope**
- Guard scripts and guard tests (the maintainer initializes git and activates the hooks before this spec runs; see [specs/README.md](../README.md#step-by-step))
- Dev container (a single image: `Dockerfile` and `devcontainer.json`), including PostgreSQL server binaries and pgvector for disposable test databases, and `scripts/dev/with-test-db.sh`
- Claude Code project configuration and the Microsoft Learn Model Context Protocol (MCP) server
- CI workflows for the guards (secrets, Current Procedural Terminology (CPT) content, commit messages, shell scripts, docs links, Mermaid)
- Dependabot for GitHub Actions and dev container features
- `docs/development.md` (initial version: environment, the three local workflows, guards)

**Out of scope** (Spec 2): application code, the application's `compose.yaml` (including its database and local credentials), Bicep, Helm, build/test/accuracy/CodeQL workflows, CONTRIBUTING.md, SECURITY.md.

**Starter files already present:** `README.md`, `AGENTS.md`, `CLAUDE.md`, `LICENSE` (the GNU Affero General Public License (AGPL) 3.0 text), `NOTICE` (copyright and `AGPL-3.0-only`), `.gitignore`, `.gitattributes`, `.editorconfig`, `.githooks/pre-commit`, `.githooks/pre-merge-commit`, `.githooks/commit-msg`, `.claude/settings.json`, `.claude/hooks/guard-bash.js`, `scripts/dev/install-gitleaks.sh`, `.vscode/extensions.json`, `.vscode/settings.json`, `specs/`. Read `AGENTS.md` first; its rules apply throughout.

## 2. Operating rules for this run

- Run all milestones to completion without stopping for approval, except where Claude Code asks: Docker, the pinned Dev Containers command-line interface (CLI) and `scripts/dev/run-tool.sh` run outside the Bash sandbox, so each run needs the maintainer's approval; after D6, so do edits to the protected guard files. Milestones are checkpoints with gates ([section 4](#4-gate-applies-to-every-milestone-from-d1)).
- **Bash sandbox.** `.claude/settings.json` enables the Claude Code Bash sandbox with the unsandboxed retry turned off (`allowUnsandboxedCommands: false`) but does not yet require it (`failIfUnavailable: false`). The commands above are listed in `sandbox.excludedCommands` and in `ask` rules. Do not change the sandbox settings except as D6 specifies, and keep a list of the commands that ran outside the sandbox for D6.
- **Host safety.** Do not install system packages or change host configuration (apt, brew, Docker settings, shell profiles). If a required host tool is missing, record it as a blocker with the exact install command and stop.
- **Host tool runner.** Until D2 builds the dev container, tools the host lacks (`shellcheck`, `lychee`, mermaid-cli) run from container images pinned by digest, through `scripts/dev/run-tool.sh` (created in D1: uses the native binary if present, otherwise the pinned image with a read-only mount and no network). gitleaks is native on the host (installed by the maintainer with `scripts/dev/install-gitleaks.sh`), so commits never need Docker. From D2 onward, run tools inside the dev container with `npx --yes @devcontainers/cli@0.91.0 exec`. Use this exact pinned invocation everywhere; it is what the sandbox exclusion and `ask` rule match.
- **Hooks.** Never run `git init` over an existing repository and never change `core.hooksPath`. Check activation with `git rev-parse --git-path hooks` (must print `.githooks`).
- **No Azure sign-in, no pushing, no remotes.**
- Verify current versions and settings from official sources rather than memory. Until D3 adds the Microsoft Learn MCP server and the maintainer approves it, use official web documentation. Pin versions; record them in `docs/development.md`.
- Update `specs/01-dev-environment/progress.md` before and after every step. Before each step, record the exact next action and the last passing checkpoint. Keep steps small enough to verify and resume independently.
- **Stuck rule.** When a check fails within a step, log in `progress.md` (Attempts) the check, a short error signature and each attempt with its result.
  - **Diagnose:** after two materially different attempts fail with the same error, or when the next idea is one already tried or re-applies a reverted change, stop and diagnose: re-read the governing spec section and the overlapping architecture decision records (ADRs), check official documentation rather than memory, and if the cause is still unclear, give the failure and the attempt log to a subagent that has not seen the work. Attempt again only with a new hypothesis.
  - **Limit:** three attempts at the same blocker without verified progress end the attempts. Verified progress means a failing check now passes and stays passing; a fixed failure that returns is the same blocker. If independent work in the milestone can continue, park the blocker in `docs/open-items.md` and continue, but the milestone's gate passes only when every required check passes. Otherwise set `BLOCKED` with the log; at a gate, [section 4](#4-gate-applies-to-every-milestone-from-d1) applies.
  - **Slow commands:** give each command a timeout suited to it, run long builds and tests in the background and check their progress before rerunning, and stop any server or watcher started for the task. Never change timeout or permission settings to get past a limit.
  - **Dependencies:** retry a likely transient network, tool or service outage with bounded backoff. When progress needs a service to recover or a maintainer approval, record what is needed instead of counting attempts. List the approvals an unattended phase will need before it starts, and never remove an ask rule to avoid a prompt.
  - **Checks stay intact:** never skip or delete a test, loosen a lint, guard or sandbox setting, or rewrite a test to match the code instead of the spec. An expected value changes only when an authoritative source shows the test is wrong, with that source recorded beside the test, so the gate reviewer can tell a correction from a change made to pass.
- **Decisions (ADRs).** Record decisions in `docs/adr/` in Markdown Architectural Decision Records (MADR) format, in one numbered sequence that Spec 2 continues. Each ADR states its status (Proposed, Accepted, or Superseded by a linked ADR) and its affected scope: the milestones or sections of either spec it governs. A decision changes only through a new ADR that links the one it replaces, which is marked superseded and kept. At the start of every milestone and on every resume, read the accepted ADRs whose scope overlaps it.
- **Sandbox stubs** (Claude Code issue #78419). Inside the Linux sandbox, protected paths that don't exist yet (shell startup files, Git and editor configuration, `.mcp.json`, parts of `.claude/`) appear as placeholders: read-only `/dev/null` character devices or empty directories. `git add -A` and `git add .` fail on them, so stage explicit paths (`git add -- <paths>`). Treat an untracked path as a stub only when `[ -c "$path" ] && [ ! -L "$path" ]` holds; leave empty directories and anything unclear alone and ask the maintainer to check it outside the sandbox. Never commit or delete a stub, and never add stubs to `.gitignore`.

## 3. Milestones

### D0 Preflight and resume

D0 only checks and records; it makes no commit.

1. If `specs/01-dev-environment/progress.md` exists, follow the resume procedure for its status:
   - `IN_PROGRESS`: read it, confirm `git log` shows the recorded last checkpoint (none before D1), run `scripts/guards/test-guards.sh` if it exists, and check `git status`, including untracked files. Report any uncommitted work. Before the first commit (`git stash` needs one), finish the interrupted step in place. After it, either finish the step or set the step's files aside with `git stash push --include-untracked -- <paths>`, naming them (section 2, sandbox stubs), and redo it from the last checkpoint. Never discard work silently.
   - `BLOCKED`: read the blocker and any answer under it; continue only if it is resolved.
   - `COMPLETE`: print the hand-off message and stop.
2. Otherwise create `progress.md` (format in [section 5](#5-progressmd-format)) with status `IN_PROGRESS`.
3. Check host prerequisites and record versions: `git`, `docker` (daemon running, `docker info`), `node` and `npm` (for `@devcontainers/cli` via `npx`), `bash` 4.4+, Claude Code (the VS Code extension or the CLI; record which, and its version: the extension's version is the Claude Code version it bundles), an `awk`, and `gitleaks` at the version pinned in `.githooks/pre-commit`. These match the "Before you start" list in `specs/README.md`. Also record whether `kind`, `kubectl`, `helm` and `yq` are present at the pins in `scripts/dev/install-host-tools.sh` (created in D1); they are needed from D5 for the host-side `kind` check.
   - **Sandbox prerequisites** (Linux and WSL; macOS needs none): WSL 2, not WSL 1; `bwrap` (bubblewrap) and `socat`; and that bubblewrap can create a namespace (`bwrap --ro-bind / / --dev /dev --proc /proc true`). If Ubuntu's AppArmor restricts unprivileged user namespaces, record a blocker with the fix from the current Claude Code sandboxing docs for the maintainer to apply. Do not change host configuration yourself.
   - **Sandbox active:** a sandboxed `touch` of a file in the home directory outside the project must fail. If it succeeds, delete the file and record that the sandbox is not active on the host.
   - **Approval boundary:** print only the `permissions` of the user-level and local Claude Code settings (`jq .permissions`). While the project's matching `ask` rule exists, it outranks such an allow rule from any settings file and the prompt still appears; an allow rule matching `docker`, `scripts/dev/run-tool.sh` or the Dev Containers CLI would take effect silently if that `ask` rule were narrowed or removed, letting commands that run outside the sandbox run without approval. If one exists, record a blocker naming the rule and file; continue only after the maintainer removes it or writes `Accepted` under the blocker.
   - **Repository location** (WSL only): the repository is on the WSL filesystem, not under `/mnt/<drive>/`. If it is not, record a blocker explaining why (file watching, performance and permissions) and how to move it. On macOS and native Linux any local folder is fine.
4. Confirm the maintainer bootstrap: the folder is a git repository on `main`, `git rev-parse --git-path hooks` prints `.githooks`, every file in `.githooks/` is executable, `git config --local --type=bool --get breakingb.requireNoreplyEmail` prints `true` (the no-reply opt-in; agents commit only in clones that have it), `git config --local --type=bool --get breakingb.rejectAiAttribution` prints `true` (the artificial intelligence (AI) attribution opt-in; spec runs are the maintainer's), and `user.name` and `user.email` are set in the repository's local config. If not, record a blocker with the exact commands from [specs/README.md](../README.md#step-by-step) step 1 and stop. Record separately whether the Bash sandbox protects `.git/config`: a sandboxed `touch .git/config` must fail. The opt-in can be switched off only by editing that file, so if the probe succeeds, record that the opt-ins are protected by the maintainer's review alone while the sandbox is inactive. Also record whether `.claude/settings.local.json` has the `attribution` block from step 1 (read only; agents cannot write that file). Do not block on it: the hook rejects attribution in this clone either way.

**Done when:** prerequisites and the bootstrap are confirmed and recorded, or a blocker is recorded.

### D1 Repository and guards

1. Ensure all `*.sh` files and `.githooks/*` are executable (`chmod +x`); extracting a zip can drop the executable bit.
2. **Refactor guard logic into shared scripts** so hooks and CI run identical checks:
   - `scripts/guards/check-files.sh`: forbidden file names and raw Centers for Medicare & Medicaid Services (CMS) / licensed data files. This is the single forbidden-path inventory for the hook and CI; every pattern in the secrets and licensed-data groups of `.gitignore` must be in it, with the same documented exceptions (`.env.example`, `deploy.env.example`).
   - `scripts/guards/check-cpt.sh`: CPT content in the full staged content of every changed text file (staged mode) or every file changed by each commit (range mode). Format-aware for comma-separated and tab-separated values (CSV/TSV) columns, Markdown tables, multi-line code and modifier lists and electronic data interchange (EDI) composites. It carries the single list of CPT shapes and the check scope from the hook's CPT section: blocking checks look only at the value in procedure-code and modifier fields, code and modifier columns, EDI positions and labeled prose; a non-blocking review report flags Category II/III shapes elsewhere, with path, line and category only; exceptions are value-specific (`cpt-guard: allow-value=<value>`), never whole-line or whole-file; there is no CPT path allowlist.
   - `scripts/guards/check-personal.sh`: the effective author and committer identity (`git var`; blocking only in clones with the no-reply opt-in, read with `git config --local` so per-command overrides cannot change it; a warning elsewhere), home-directory paths, personal email addresses, local username and hostname (whole-word, skipping generic container names and the public GitHub handle; a local heuristic only), Azure subscription and tenant identifiers (IDs), public IPv4 and IPv6 addresses; exceptions apply per token, never per line; allowlist file `.personal-info-allow` (exact `email:` and `guid:` entries); there is no whole-line marker and no file-wide exemption
   - `scripts/guards/check-commit-msg.sh`: Conventional Commits for every commit, and AI attribution only in clones with `breakingb.rejectAiAttribution` set to `true` (read with `git config --local` so per-command overrides cannot change it; a malformed value blocks). Elsewhere, including CI, attribution is the committer's choice
   - `scripts/guards/check-host-config.sh`: configuration that runs on the maintainer's machine. Given `.devcontainer/devcontainer.json` (`privileged`, `runArgs`, `mounts`, `capAdd`, `securityOpt`), the effective Compose configuration (`docker compose config`, never printed), rendered Helm manifests (install and upgrade renderings, including hook resources) and the `kind` configuration, it rejects privileged services or pods, Docker socket mounts, host paths outside the repository, host networking, added Linux capabilities and anything that breaks the Restricted Pod Security Standard ([Spec 2 SEC-08](../02-application/spec.md#16-security)); for Helm charts it also rejects functions that make renderings differ between check and install, such as `lookup` and random values. It runs in the guard tests, in `guards.yml` (D4) and first in the host test script (Spec 2 K8S-03).
   - `.githooks/pre-commit`, `.githooks/pre-merge-commit` and `.githooks/commit-msg` become thin wrappers. Preserve every rule in the current hooks. Findings print the path, line and category only, never the matched value; allowlists are read from the index.
3. **Pin gitleaks** to the current release, with one version shared by the hook, `scripts/dev/install-gitleaks.sh` (per-platform Secure Hash Algorithm (SHA)-256 checksums), the dev container (D2, a binary verified by checksum), the hook's Docker fallback (image digest) and the guard CI workflow (D4). The starter pins 8.30.1; update all of them together, and make `test-guards.sh` fail if they disagree (the CI workflow joins this check once D4 creates it). The hook requires a native gitleaks to be the pinned version and reports which scanner ran. Keep the fallback's read-only mount, `--network none` and path-specific `safe.directory`. The fallback image is fixed to the pinned digest and never read from the environment (the starter hook no longer accepts a `GITLEAKS_IMAGE` override), so the scanner the hook reports is always the pinned one; failure tests substitute scanners only through the test's `PATH`. Add `.gitleaks.toml` extending the default rules, with allowlists only for clearly synthetic fixtures. Test the pinned release against staged files git treats as binary and record the result. Also create `scripts/dev/install-host-tools.sh` on the same pattern: pinned `kind`, `kubectl`, `helm` and `yq`, each with per-platform SHA-256 checksums verified against the official release pages, installed into `${INSTALL_DIR:-$HOME/.local/bin}`; CI uses the same pins.
4. Create `.personal-info-allow` with a header comment explaining its purpose and format (`email:` and `guid:` lines; `guid:` only for public constants such as Azure built-in role definition IDs, each verified against the Azure built-in roles page and with a comment naming the role); leave them otherwise empty.
5. **Write `scripts/guards/test-guards.sh`**, a self-contained test suite that creates a temporary repository, copies the guards in, and asserts the cases below. It builds every CPT-shaped test string at runtime from fragments, so the file itself contains no literal match; describe such strings by shape, never by example, using the shape list in the hook's CPT section. It uses the real gitleaks (native or the pinned image); a stub is used only to test the wrapper's failure paths.
   - blocked files: `.env`, a `.pem`, `deploy.env`, a kubeconfig outside `docs/` or not Markdown, a file under `data/raw/` and `cpt/` (Markdown and mapping files included), a file named like a CMS relative value unit (RVU) or Addendum B data file (with and without an extension), `specs/*/progress.md` with `git add -f` (a plain `git add` must be refused by `.gitignore`), and every `.gitignore` secrets and licensed-data pattern force-added
   - allowed files: a Markdown doc named after a CMS file (for example `opps-addendum-b.md`), an ingestion mapping file (`*.mapping.json`), a Markdown doc about kubeconfigs under `docs/`
   - blocked CPT content, checked only where a code or modifier is expected: a five-digit code and four-digit codes with each suffix letter (F, T, U, M, A and an unused letter, in either case) in a procedure-code field (JavaScript Object Notation (JSON), YAML Ain't Markup Language (YAML), TypeScript and C#; single values, same-line and multi-line lists), a CSV code column, a Markdown table code column, an EDI `HC` composite (with `:` and `>` separators, and as the second composite on a one-line file) and labeled prose; a two-digit modifier and a digit-and-P modifier in a modifier field (single-line, multi-line and unquoted), an EDI modifier position, a modifier column and prose; a CPT modifier in the second of two modifier fields on one line; a value in backticks after a prose label; a CPT-style value in a file that a `.cpt-guard-allow` glob would once have exempted (the file is retired); CPT-style content in `src/`, `specs/` and root Markdown files, and in a file whose name has non-ASCII characters
   - allowed: `.env.example`, a fixture using Healthcare Common Procedure Coding System (HCPCS) Level II codes (for example `E0130`) and Level II modifiers, two-letter and letter-and-digit (`RR`, `NU`, `KX`, `E1`), a synthetic `TEST-0001` code, ZIP codes in non-code context, a ZIP-labeled value (a `zip`, `zipCode` or `postal_code` key, "ZIP code" prose, ZIP+4) on the same line as an HCPCS Level II code, a value exempted with `cpt-guard: allow-value=<value>` (while a second finding on the same line still blocks, and the retired whole-line `cpt-guard: allow` exempts nothing), ordinary values outside code contexts (a Kubernetes central processing unit (CPU) value in millicores on the same line as a Level II code, a five-digit timeout next to a `serviceName` field, video resolutions, decades and memory sizes), an unlabeled Category III shape in prose (it passes, and the review report lists it without the value), a five-digit value under a key that is not a code field (for example `procedureCount`, `errorCode`), a five-digit value after the closing bracket of a multi-line code or modifier list, a valid `feat:` and `checkpoint:` subject, a git-generated merge commit, a `Revert "<subject>"` commit, human co-authors named Devin or Jules, prose about AI-generated output in a message body
   - blocked CPT content next to an exemption: a five-digit procedure value on the same line as a ZIP-labeled value
   - blocked commits: a gitleaks test secret, a non-Conventional subject, a `Merge ...` subject outside a merge; with the attribution opt-in `true`, also an AI `Co-Authored-By` or `Assisted-by` trailer (including AI bot identities), a "Generated with" or "Generated by AI" attribution line, Claude Code and Codex session or task links, and the same attribution when the commit tries to switch the opt-in off with `git -c`, `GIT_CONFIG_*` variables or `--config-env`
   - attribution opt-in unset or `false`: the same AI trailers, lines and links pass, while a non-Conventional subject still blocks; a malformed opt-in value blocks with a clear message
   - the scanner: a native gitleaks at the pinned version runs and is reported; a different native version blocks; an exported `GITLEAKS_IMAGE` does not change the image the Docker fallback runs
   - blocked when gitleaks and Docker are both unavailable (simulate by PATH manipulation)
   - personal information (simulate the local username and hostname with `USER` and a fake `hostname` on `PATH`): `/home/<name>/` and a bare `/home/<name>`, `/Users/<name>/`, `C:\Users\<name>\`, a personal email address, the local username or hostname as a whole word, a globally unique identifier (GUID) next to "subscription" or "tenant" or after `-s`/`--subscription`/`--tenant`, a public IPv4 or IPv6 address, an unlabeled four-part number, a home path whose name is `app` or `dev`, an address at `github.com` other than `git@github.com` and lookalike domains, an allowlisted role ID on the same line as a subscription ID, and a disallowed value on the same line as an allowed one; allowed for the generic container and CI homes (`/home/vscode/`, `/home/runner/`), placeholders such as `/home/<you>/`, `example.com` and no-reply addresses, `git@github.com`, an address or GUID listed in the staged `.personal-info-allow` (an unstaged entry does not count), the username inside a longer word, an all-zero GUID, private and documentation IPv4 and IPv6 ranges, a four-part version in a version field (`version`, `<Version>`, `AssemblyVersion(...)`, `FileVersion:`) or with a `v` prefix, an allowlisted value while a second finding on the same line still blocks (the retired `personal-info: allow` marker and `path:` entries exempt nothing), and a username equal to the public GitHub handle
   - commit identity, **strict mode** (opt-in `true` in the test repository's `.git/config`): blocked for a non-no-reply author email set in config, with `--author`, with `GIT_AUTHOR_EMAIL`, with only `GIT_COMMITTER_EMAIL`, on an empty commit and on an automatic merge; still blocked when the commit tries to switch the opt-in off with `git -c`, `GIT_CONFIG_COUNT`/`GIT_CONFIG_KEY_0`/`GIT_CONFIG_VALUE_0` or `--config-env`; a malformed opt-in value blocks with a clear message
   - commit identity, **contributor mode** (opt-in unset or `false`): a clean commit with a regular email passes with a warning; the same identity committing a personal email address, a home-directory path or a CPT-shaped value is still blocked; with a malformed no-reply-like author address, the local username is not exempted as a GitHub handle
   - findings and warnings never echo the matched value (author or committer email, address, code)
   - `check-host-config.sh` on synthetic fixtures: blocked for a privileged service or dev container configuration, a Docker socket mount, a host path outside the repository, host networking, an added capability, a pod that breaks Restricted Pod Security (including a Helm hook Job), and a chart template using `lookup` or a random function; allowed for the clean fixtures
   - `.claude/hooks/guard-bash.js` cases (step 6)
   - the full starter repository commits cleanly (no false positives on the repository's own files)
   The test never writes outside its temporary directory and never commits a real secret to this repository.
   **Portability:** the guards use Portable Operating System Interface (POSIX) awk features only (no `IGNORECASE` or other gawk extensions; use `tolower()`; no `{n}` intervals, no empty alternatives, no bracket expressions starting with `[:`; avoid regex constructs that crash mawk, such as repeated groups nested inside alternations). `test-guards.sh` runs the full suite once per awk implementation available (`mawk`, `gawk`, `busybox awk`) by placing each first on `PATH`, and fails if any implementation gives a different result. Install `gawk` and `busybox` in the dev container so all three are exercised there and in CI.
6. Verify `.claude/settings.json` against the **current** Claude Code settings documentation: it has no `attribution` block (attribution is each committer's choice), and the block that step 1 of `specs/README.md` puts in the maintainer's `.claude/settings.local.json` uses the current keys (currently `attribution.commit`, `attribution.pr`, `attribution.sessionUrl`; if they changed, fix the runbook and record in `docs/open-items.md` what the maintainer must change in that file); permission rule syntax, and that deny rules cover pushing, remotes, hook bypass, `az login` and secret paths. Verify the `PreToolUse` hook schema and that `.claude/hooks/guard-bash.js` blocks hook bypasses (`--no-verify` and its abbreviations, `commit -n`, `core.hooksPath` in any case, `commit-tree`/`update-ref`, removing or `chmod -x` on `.githooks/`, including nested in `bash -c "..."` and through `/bin/rm`), pushes that prefix-based deny rules miss (`git -C . push`, `cd x && git push`), and unparseable input; and that it allows `git status`, `git log -n 5`, normal commits, `git stash push`, reading the hooks path and `docker run --rm ...` commands that mention `.githooks/`. Document the hook as a boundary heuristic, not a shell parser. Verify the `sandbox` keys against the current settings reference. Add these cases to `test-guards.sh`. Record the Claude Code version verified. Fix anything outdated; do not weaken any rule. Also: verify the session and task link patterns in `.githooks/commit-msg` against the current Claude Code and Codex link formats from their official docs (the Codex task-link pattern has not been verified); and list deny rules that now protect paths nothing uses (currently `Read(./.devcontainer/.env)` and `Read(//run/secrets/**)`) in `docs/open-items.md` for the maintainer to decide, without removing them. The git hooks remain the enforcement layer for every tool regardless of these settings.
7. Create `docs/development.md` as a stub (title, table of contents, "completed in D5") so links to it resolve.
8. The D1 gate's checkpoint commit `checkpoint: D1 repository and guards` is the first commit; the hooks must pass. If the hook blocks because the git author or committer email is not a GitHub no-reply address, do not change git configuration yourself: record a blocker telling the maintainer to run `git config --local user.email "<id>+<username>@users.noreply.github.com"` (from GitHub Settings > Emails), and stop.

**Done when:** all guard tests pass, hooks are active, and the first commit exists.

### D2 Dev container

Create `.devcontainer/` with `devcontainer.json` and `Dockerfile`: a single-image dev container, not a Compose-based one.

**Topology (decided; record it in an ADR)**
- **Three local workflows.** Trying Breaking B: `docker compose up` on the host. Building it: Reopen in Container. Kubernetes tests: host scripts (D5 here; `scripts/dev/host-test.sh` in Spec 2). Codespaces is not supported in this version; the ADR records the later try-it path (`runServices` with published images, a private-port warning, tests in a real Codespace).
- **The host owns Docker.** The dev container is a single-image tooling environment: unprivileged, with no Docker socket, no Docker-in-Docker, no host credentials and no database credentials. It does not join a Compose project; the persistent application and its database run in host Docker Compose ([Spec 2 LOC-01](../02-application/spec.md#226-local-evaluation)). Do not enable `sandbox.enableWeakerNestedSandbox` without an ADR.
- **Disposable test databases.** On Linux, Claude Code's sandbox gives each sandboxed command its own network namespace with no route to the network, and that command's `localhost` is private to it (verify against the current sandboxing docs), so agent-run tests cannot reach a database in Compose. `scripts/dev/with-test-db.sh <command>` therefore starts a disposable PostgreSQL with pgvector inside the same command: a fresh data directory in a temporary location; listening only on `127.0.0.1` on a free port; Unix sockets disabled (`unix_socket_directories = ''`), since the sandbox may block them; trust authentication on that private loopback, so no credential exists; `CREATE EXTENSION vector`; the command run with the connection string in its environment; and the instance and its files removed afterward, including when the command fails. The server and pgvector match the PostgreSQL major version that is generally available on Azure Database for PostgreSQL Flexible Server (verify both, and that the pgvector version is supported there). Integration tests (Spec 2 TST-09) and CI use this runner; it is for automated tests, and browser use goes through host Compose.
- **Review before the first host run.** Before the first `build` or `up` with the Dev Containers CLI, show the maintainer `devcontainer.json` and the Dockerfile and run `check-host-config.sh` on the configuration; the approval prompt shows only the command, not the files.

**Tools** (pin versions; prefer official dev container features, otherwise install in the Dockerfile with checksum verification)
- .NET 10 software development kit (SDK)
- Node.js long-term support (LTS) and npm (Angular CLI via the project's own dependencies, not a global install)
- Azure CLI with Bicep, Azure Developer CLI (`azd`)
- `kubectl` and `helm` (for chart validation; `kind` runs on the host, not in the container)
- GitHub CLI (`gh`), `jq`, `yq`
- `gitleaks` (pinned, checksum-verified), `shellcheck`, `lychee` (link checker)
- `gawk` and `busybox` alongside the default `mawk`, so the guard tests verify awk portability
- `bubblewrap` and `socat`, for the Claude Code Bash sandbox
- PostgreSQL server, client (`psql`) and pgvector, at the major version chosen above (for `with-test-db.sh`)
- `k6` (load testing)
- Claude Code (official dev container feature, `ghcr.io/anthropics/devcontainer-features/claude-code`): it installs the CLI and, when VS Code attaches, adds the Claude Code VS Code extension (verify against the feature's manifest)

**Configuration**
- `remoteUser` non-root.
- **No host credential mounts:** do not mount `~/.azure`, `~/.ssh`, `~/.kube`, Docker credentials or `gh` config.
- **No forwarded Git credentials.** Commits are made in the container and pushed from the host, so the container needs only the repository's local `user.name` and `user.email`. Turn off the editor's Git credential sharing, Secure Shell (SSH) and signing agent forwarding, and copying of the host `.gitconfig` into the container, using the setting names in the current Dev Containers documentation. Set them in `devcontainer.json` or `.vscode/settings.json` where their scope allows; never in the shared `.git/config` (`git config --local`), which would also stop the host from pushing. A setting that only works in the maintainer's VS Code user settings goes under **Manual steps** in `docs/open-items.md` with its exact name and value; agents never edit host user settings. The attached session is verified in Spec 2 A0.
- A named volume for Claude Code's configuration, with `CLAUDE_CONFIG_DIR` set to the mount path in `containerEnv`, so sign-in and `~/.claude.json` survive container rebuilds (verify against the current Claude Code dev container docs). A second named volume at `~/.codex` keeps the Codex sign-in.
- Document the host's minimum Docker resources: at least 4 CPUs and 8 GB memory for the stack, 16 GB recommended when the host also runs `kind` (provisional; replaced with values measured by the Spec 2 host test).
- No `forwardPorts` by default; the host Compose stack publishes its own ports on `127.0.0.1`. Spec 2 may add forwarded ports for processes run inside the dev container, chosen not to clash with the Compose stack.
- `customizations.vscode.extensions`: **only the core set**, installed automatically on every container start, sorted alphabetically. Core: Angular (`angular.ng-template`), ESLint (`dbaeumer.vscode-eslint`), EditorConfig (`editorconfig.editorconfig`), Prettier (`esbenp.prettier-vscode`), GitHub Actions (`github.vscode-github-actions`), Bicep (`ms-azuretools.vscode-bicep`), C# (`ms-dotnettools.csharp`), Playwright (`ms-playwright.playwright`), Codex (`openai.chatgpt`), YAML (`redhat.vscode-yaml`). Once D2 creates `devcontainer.json`, the core set is maintained there. Mermaid preview is built into VS Code 1.121 and later, so no Mermaid extension is needed; state the minimum VS Code version. **Host-only and optional recommendations** live only in the starter file `.vscode/extensions.json`, which never lists the core set, so each extension has one home. Host-only extensions (Container Tools, PostgreSQL, Dev Containers, WSL) are never installed in the container, because Docker and the Compose database live on the host. Optional ones are installed by choice: C# Dev Kit because of its license conditions for organizations, and Claude Code because it is a host choice (the dev container feature supplies it in the container). Document the core and optional sets, and why, in `docs/development.md`, including C# Dev Kit's license conditions for organizations; the build needs only the .NET SDK. Before using the lists, verify every extension ID in the core set and in `.vscode/extensions.json` against the current Visual Studio Marketplace (extensions get renamed or merged, for example Docker into Container Tools and the Foundry extension into Foundry Toolkit), and update `.vscode/extensions.json` if anything changed.
- `postCreateCommand` runs `scripts/dev/post-create.sh`, which: activates the hooks (`core.hooksPath` set to `.githooks`) and verifies `git rev-parse --git-path hooks`, marks scripts and hooks executable, verifies that no database or host credentials are mounted, and verifies each tool and prints versions. It does not run the guard tests, which are slow ([section 4](#4-gate-applies-to-every-milestone-from-d1) says when they run).
- `postStartCommand` prints two reminders: the app runs in Compose on the host (`docker compose up` in a terminal on your machine), and *do not run `az login` during autonomous build runs*.

**Done when:** `npx --yes @devcontainers/cli@0.91.0 build --workspace-folder .` succeeds.

### D3 Agent and editor tooling

1. `.mcp.json` with the **Microsoft Learn MCP server** (verify its current endpoint and transport). Do not add servers that require Azure credentials; document in `docs/development.md` how to add the Azure MCP server during the deployment phase with `/mcp` in the extension or `claude mcp add`, at local scope. Project servers need a one-time approval by the maintainer in an interactive session; add it to the manual steps.
2. Verify the starter files `.vscode/extensions.json` and `.vscode/settings.json`: `extensions.json` has the host-only and optional groups described in D2, each sorted alphabetically, and none of the core set; `settings.json` has the formatter and editor settings (format on save, line feed (LF) line endings, final newline, Markdown wrapping and the excludes).
3. Confirm `CLAUDE.md` imports `AGENTS.md` and loads in a Claude Code session.

**Done when:** `.mcp.json` is valid and an MCP `initialize` request to the Microsoft Learn endpoint succeeds; where the CLI is installed, `claude mcp list` also shows the server (connected or pending approval). Confirming the server with `/mcp` in the extension, including any pending project approval, is recorded as a manual step.

### D4 Guard CI

Create workflows in `.github/workflows/`. Pin every action to a full commit SHA with a version comment. Use least-privilege `permissions:` per job.

- `guards.yml` (push and pull request), with full history fetched (`fetch-depth: 0`):
  - enumerate every commit the push or pull request introduces (`git rev-list` from an explicit base: the pull request base, or the push's `before` SHA; when that SHA is all zeros or missing (a new branch, or a force push whose old tip was not fetched), every commit not reachable from the default branch, except for a push to the default branch itself, which scans every commit reachable from the pushed tip, because the fetched default branch already points at that tip and would exclude everything); handle root commits (`--root`) and merges (diff against the first parent)
  - for each commit: `scripts/guards/check-files.sh`, `scripts/guards/check-cpt.sh` (blocking findings fail; review-report entries are printed with path, line and category only) and the content part of `scripts/guards/check-personal.sh`; scanning only the net diff would miss material added in one commit and removed in a later one
  - gitleaks over the same commits, installed with `scripts/dev/install-gitleaks.sh` (the shared pin), with its reported version checked before scanning
  - `scripts/guards/check-commit-msg.sh` for every commit (Conventional Commits only: CI has no opt-in, so attribution stays the contributor's choice)
  - `scripts/guards/check-host-config.sh` on the host-run configuration that exists: the dev container configuration, the effective root Compose configuration, the `kind` configuration and the rendered Helm chart (install and upgrade renderings)
  - `shellcheck` on all shell scripts and hooks
  - `scripts/guards/test-guards.sh`, only when the guards, their tests or the tools they use change; also weekly and on demand. Every other check in this workflow runs on every push and pull request
- `docs.yml` (push and pull request):
  - `lychee --offline --include-fragments` for relative links and anchors across all Markdown. List exactly the planned targets that do not exist yet (documents Spec 2 creates, linked from `README.md`) in a `planned-docs` exclusion in `lychee.toml`, with a comment that Spec 2 removes each entry when it creates the document and that the list must be empty at Spec 2's milestone F1. Do not exclude anything else.
  - render every Mermaid block with mermaid-cli and fail on errors
- `docs-external-links.yml` (weekly schedule and manual): lychee for external links, reporting failures without blocking builds
- `.github/dependabot.yml`: weekly, grouped updates for `github-actions` and `devcontainers`. Spec 2 adds NuGet, npm and Docker.

The workflows must pass when run locally where possible (for example with the same scripts), since they cannot run on GitHub until the maintainer pushes. Test the commit selection with a scratch repository and the same script: the first push to the default branch (every commit scanned), a later push with a valid base, a new branch, a force push whose base is missing, and a pull request.

**Done when:** every check the workflows run passes locally.

### D5 Validate the container end to end

Using the Dev Containers CLI (`npx --yes @devcontainers/cli@0.91.0 up` and `exec`):

1. All tools respond with their pinned versions.
2. Hooks are active inside the container; `test-guards.sh` passes inside the container.
3. The container has no Docker access (no socket; Docker commands fail). On the host, `kind create cluster` succeeds with the tools from `scripts/dev/install-host-tools.sh`, then delete the cluster; if the tools are missing, set `BLOCKED` with the install command for the maintainer.
4. In a regular container shell, `scripts/dev/with-test-db.sh` starts a disposable PostgreSQL on `127.0.0.1` with Unix sockets disabled, `CREATE EXTENSION vector` succeeds, a query from the child command succeeds, and the instance and its files are gone afterward, including after a child command that fails.
5. The sandbox prerequisites (`bubblewrap`, `socat`) are in the image. The signed-in check through Claude Code runs at the start of Spec 2 (A0), because Claude Code is signed in inside the container only after the hand-off.
6. Claude Code is installed; its configuration volume persists across a container rebuild.
7. No host credentials are visible inside the container (`~/.azure` and `~/.kube` absent or empty; `~/.ssh` absent, empty or holding only a regular `known_hosts` file, with neither path a symlink or mount), there is no Docker socket, and no database credentials are mounted. Credentials the editor forwards when it attaches are not visible through the CLI; Spec 2 A0 checks them in the attached session.
8. From inside the container, `.mcp.json` is present and an MCP `initialize` request to the Microsoft Learn endpoint succeeds (proving the endpoint and the container's network). Record whether `claude mcp list` works there before sign-in. A real query needs a signed-in Claude Code session in the container, which exists only after the hand-off, so it is a manual step (D6).
9. In a regular container shell, record whether bubblewrap can create a namespace (`bwrap --ro-bind / / --dev /dev --proc /proc true`). This is diagnostic: it predicts, but does not replace, the signed-in probe in Spec 2 A0, and it passes once its result is recorded, whether bubblewrap works or not. If it fails, record why, report it at hand-off (D6), and do not weaken the sandbox or the container to make it run; A0 decides whether Spec 2 can proceed.

Complete `docs/development.md` (initial version) with a table of contents: the dev container and what it contains (with versions), the **three local workflows** (a table: trying it with `docker compose up` on the host, building in the dev container, Kubernetes tests from the host), who runs Docker and why the dev container has none, **disposable test databases** (`with-test-db.sh`, and why agent-run commands cannot reach the Compose database: sandbox network isolation), local Uniform Resource Locators (URLs), guards and how to run their tests (linking to the CPT section of the hook for the shapes it checks, without restating them), the no-`az login` rule for build runs, **commits and pushes** (the agent commits locally in the container; the maintainer pushes from the host, so the container has no Git credentials; checkpoint commits are unsigned, and a branch that requires signed commits is handled on the host when publishing), adding the Azure MCP server for deployment, a **Bash sandbox** section (what it isolates, which commands run outside it and why, how approvals work), **Claude Code in the extension or the CLI** (permission modes, `/sandbox`, `/mcp`, resuming a session), **working outside the container** (the core extensions are listed in `.devcontainer/devcontainer.json`; host contributors need the pinned gitleaks from `scripts/dev/install-gitleaks.sh`, with its version check, because the commit hook requires it; `bubblewrap` and `socat` only for Claude Code sandboxing on Linux or WSL; contributors working entirely inside the dev container need neither; the host tools from `scripts/dev/install-host-tools.sh` for the Kubernetes tests), **host-run files** (the dev container configuration, `compose.yaml`, Dockerfiles, host scripts and the `kind` configuration run on the maintainer's machine, so `check-host-config.sh` checks them and the maintainer reviews the host scripts and Dockerfiles before running them; the host test leaves the maintainer's Compose stack, ports and kubeconfig untouched), and a **sandbox fallback** section (if Spec 2 A0's signed-in probe finds the sandbox unavailable in the container, the guard-file write locks do not exist there and only the commit hooks in the writable checkout and CI after a push remain; `failIfUnavailable: true` stops Claude Code instead of fixing that), and troubleshooting (WSL filesystem location, Docker memory, line endings, and diagrams: preview them with **Markdown: Open Preview**, built into VS Code 1.121 and later, and disable other Mermaid extensions for this workspace if they do not render). The README's Development section links here.

**Done when:** every check above passes and is recorded in `progress.md`.

### D6 Hand-off

1. Add a summary at the top of `progress.md`: what was built, pinned versions, open items, and the D5 bubblewrap namespace result.
2. `progress.md` is a local, gitignored working log, so record anything durable in committed docs: pinned versions and environment notes in `docs/development.md`, and outstanding maintainer actions in `docs/open-items.md`. Add a **Manual steps** section to both `progress.md` and `open-items.md`:
   - Create the GitHub repository `perspectivism/breaking-b` and push (optional now; required before CI runs and before deployment, see [specs/README.md](../README.md#step-by-step))
   - Enable secret scanning and push protection; protect `main`
   - Approve the project MCP server on the next interactive Claude Code start, if still pending
   - Approve or make changes to the protected guard files yourself (see the Bash sandbox section of `docs/development.md`)
   - Read the sandbox fallback section of `docs/development.md`: Spec 2 A0 first checks the sandbox inside the container and stops for your decision if it cannot run there
   - Reopen in Container, sign in to Claude Code inside the container, **do not run `az login`**; confirm with `/mcp` that the Microsoft Learn MCP server is connected and that a question using it gets an answer
   - Paste `specs/02-application/starter-prompt.md`
3. **Lock the guard files.** From here on, sandboxed commands cannot change the files that enforce the rules, and edits through Claude Code's file tools ask first. Add to `.claude/settings.json`:
   - `sandbox.filesystem.denyWrite`: `./.githooks`, `./scripts/guards/check-commit-msg.sh`, `./scripts/guards/check-cpt.sh`, `./scripts/guards/check-files.sh`, `./scripts/guards/check-personal.sh`, `./scripts/guards/check-host-config.sh`, `./scripts/dev/install-gitleaks.sh`, `./scripts/dev/install-host-tools.sh`, `./scripts/dev/run-tool.sh`, `./scripts/dev/post-create.sh` and `./.devcontainer/devcontainer.json` (they set the hooks path and the container's Git isolation, and run outside the sandbox when the container is created), `./.personal-info-allow`, `./.gitleaks.toml`, `./.github/workflows/guards.yml`, and the CI scripts it delegates to, `./scripts/ci/select-commits.sh` and `./scripts/ci/scan-commits.sh`. On Linux only a trailing `/**` works as a wildcard in these lists, so name files exactly.
   - matching `ask` rules: `Edit(/.githooks/**)` and `Edit(/<path>)` for each file above (a leading `/` anchors the rule to the project root).
   - `scripts/guards/test-guards.sh` stays editable. The sandbox already protects `.git/hooks`, `.git/config`, and (per the current Claude Code sandboxing docs) the `.claude` settings files and the `.claude/skills`, `.claude/agents`, `.claude/commands` and `.claude/hooks` directories; other new files in `.claude/` are writable. Record what the probes in step 4 establish for these paths, not what the docs say.
4. **Verify the commit path and the lock** (the lock's paths are anchored to the project root and temporary directories are writable, so the lock can only be probed in the working tree):
   - In a temporary `git worktree` under the sandbox's temporary directory (it shares the repository's hooks setting), stage a harmless file (for example a one-line Markdown note) and commit it sandboxed. The commit succeeds and the hook reports `gitleaks <pin> (native)`; with nothing staged the hook exits before the secret scan, so the file is required. Remove the worktree and its branch.
   - In the working tree, sandboxed writes to protected paths fail: `touch` of a new file in `.githooks/` (the whole directory is protected) and `touch` of an existing protected file such as `scripts/guards/check-cpt.sh` (on an unprotected file this changes only the timestamp); also `touch` of `.claude/hooks/guard-bash.js` and `.claude/settings.json`. New files next to the checkers are intentionally writable, so do not probe with one. If any probe succeeds, delete any new file it created, set `BLOCKED` and tell the maintainer to restart Claude Code so the settings load, then paste the starter prompt; D6 resumes at this step.
   - Record in `docs/development.md`: whether the sandbox was active on the host (the container is checked by Spec 2 A0 after sign-in), which commands ran outside it during this run, that approved Docker runs are outside the lock (a separate trust decision), and how the maintainer approves later changes to protected files: approve the edit prompt or edit them yourself, and run checkouts, merges, rebases and stash pops that touch them in your own terminal, since they fail inside the sandbox.
5. Run the gate and make the final checkpoint commit. Only after it succeeds, set the status to `COMPLETE` with the commit hash, then print the hand-off message:
   > Dev container ready. Next: Reopen in Container, sign in to Claude Code, then paste `specs/02-application/starter-prompt.md`. Do not run `az login`.

   If the D5 bubblewrap probe failed, add one line to the message: D5's namespace probe failed; Spec 2 A0 checks again in the signed-in container and stops for your decision if the sandbox is unavailable. Read the sandbox fallback section of `docs/development.md` first.

## 4. Gate (applies to every milestone from D1)

D0 only records checks. From D1, a milestone is complete only when all of these pass:

1. The milestone's **Done when** criteria are met.
2. `scripts/guards/test-guards.sh` passes, if the guards, their tests or the tools they use changed since it last passed.
3. `shellcheck` passes on all scripts and hooks (host tool runner before D2).
4. Markdown links, anchors and Mermaid diagrams validate (from D4 onward).
5. Docs affected by the milestone are updated in the same commit, and every acronym is spelled out on first use in each changed document (AGENTS.md writing conventions); the D1 gate does this pass over every existing Markdown file, including `specs/`.
6. An **independent review subagent** that did not do the work checks the milestone against this spec, `AGENTS.md` and the accepted ADRs whose scope overlaps it (including: checks kept intact per the stuck rule, with any expected-value change backed by its recorded source; every CPT review-report entry in the milestone's changed lines resolved, no secrets, no host credential mounts, no weakened guards or sandbox settings, pinned versions, no AI attribution, and any new or superseded ADR checked against the decisions it affects) and every finding is fixed.
7. Checkpoint commit `checkpoint: <id> <name>`; then `progress.md` is updated (locally; it is gitignored) with its hash.

If a gate fails, fix the problem and rerun the whole gate, continuing while each round makes verified progress. After three attempts at the same blocker without verified progress, stop retrying it and finish any independent work in the current milestone, then rerun the gate; that rerun is a check, not another attempt. If a required check is still blocked, record the failure and what was tried, then set `BLOCKED`. Advance only after the gate passes ([section 2](#2-operating-rules-for-this-run), stuck rule).

## 5. progress.md format

A missing file means not started; the agent writes only the statuses below.

```markdown
# Progress: Spec 1 (dev environment)

**Status:** IN_PROGRESS | BLOCKED | COMPLETE
**Current:** D2 Dev container, step 3 (installing gitleaks)
**Next action:** <the exact next command or edit, for example: rebuild the container and run `gitleaks version`>
**Last checkpoint:** <commit sha> checkpoint: D1 repository and guards

## Summary
(written at COMPLETE)

## Milestones
- [x] D0 Preflight and resume
- [x] D1 Repository and guards
- [ ] D2 Dev container
...

## Log
- <timestamp> Started D2 step 3
- <timestamp> Finished D2: Dockerfile with PostgreSQL <major> and pgvector <version>

## Decisions
- <decision> (reason)

## Assumptions and gaps
- ...

## Attempts
- <check>: <error signature>. 1: <attempt and result>. 2: ...

## Blockers
- (none)

## Manual steps
(written at hand-off)
```

## Related

- [specs/README.md](../README.md): how to run the specs
- [AGENTS.md](../../AGENTS.md)
- [Spec 2](../02-application/spec.md)
