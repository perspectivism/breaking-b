# Open items

Decisions and actions that wait for the maintainer. Agents add items here instead of leaving them only in a spec's local `progress.md`; the maintainer removes an item once it is decided or done.

## Contents

- [Decisions](#decisions)
- [Manual steps](#manual-steps)
- [Related](#related)

## Decisions

1. **Deny rules that protect paths nothing uses yet.** `.claude/settings.json` denies `Read(./.devcontainer/.env)` and `Read(//run/secrets/**)`. The single-image dev container has no `.devcontainer/.env`, and nothing mounts `/run/secrets`. They cost nothing and guard against a future change; keep or remove them. Agents never remove deny rules.
2. **Codex task-link pattern.** The commit-message guard blocks any link under `chatgpt.com/codex`. The official Codex documentation (developers.openai.com/codex, retrieved 2026-12-02) places Codex cloud under that path but does not document the task Uniform Resource Locator (URL) shape, so the exact form is unverified. The prefix match covers any task URL under that path; a task URL on another host would pass.
3. **Secrets in binary files.** Tested 2026-12-02: gitleaks 8.30.1 does not report a secret in a file that is binary by content (a NUL byte), in `git` or `dir` mode. The guards judge binary files by content alone, so attributes cannot hide a text file (architecture decision record (ADR) [0001](adr/0001-shared-guard-scripts.md)), but the Current Procedural Terminology (CPT), personal-information and secret scans all skip a truly binary file. Options: accept the gap, or add a check that blocks binary files outside an allowlist of extensions (images, fonts, archives) and review those.
4. **`.gitignore` hides Markdown docs about kubeconfigs.** The `kubeconfig*` pattern also ignores a doc such as `docs/kubeconfig-setup.md`, which the file guard allows; such a doc must be added with `git add -f`. An exception (`!docs/**/kubeconfig*.md`) would remove that step.
5. **File-name patterns that may block source files.** `check-files.sh` blocks file names that look like raw Centers for Medicare & Medicaid Services (CMS) data files (for example names containing `Addendum_B` or `PPRRVU`) everywhere except Markdown docs and `*.mapping.json` files, as Spec 1 D1 requires. A Spec 2 source file named after the file it parses (for example a parser class named after Addendum B) would be blocked. Options: name such source files differently, or extend the exception to source-code extensions under `src/` and `tests/`.
6. **Spec wording for the gitleaks fallback.** Spec 1 D1 step 3 asks to keep the Docker fallback's path-specific `safe.directory`. The fallback now scans an export of the staged files and runs no git ([ADR 0001](adr/0001-shared-guard-scripts.md)), so the setting no longer exists; the read-only mount, `--network none` and the pinned digest remain. Update the spec text if you agree.
7. **Bash guard false positives on read-only commands.** `.claude/hooks/guard-bash.js` matches the command text, not a parsed command, so a read-only command such as `grep` or `sed -n` is blocked when its text mentions a banned pattern (for example a hook bypass flag, a remote change or a `.githooks/` write). Agents work around it by putting the text in a file. Options: accept the heuristic, or exempt commands whose first word is a known read-only tool.
8. **Guard review findings recorded, not fixed (D1 gate, 2026-12-02).** Only blockers were fixed at the D1 gate: content committed through normal use, or a guard that fails open. Continuous integration (CI) (Spec 1 D4) checks every pushed commit as the backstop. Remaining:
   - CPT prose phrasings that end the labeled-value walk before the value: "The CPT code is <code>", "CPT codes (e.g., <code>)", "CPT codes such as <code>", "modifier is <value>". Fix: add connector words (is, are, e.g., i.e., such as, like, for example).
   - A Markdown or comma-separated values (CSV) modifier header written with a space ("Mod 1") is not read as a modifier column.
   - A CSV with carriage-return-only line endings (an older spreadsheet export format) is read as one line, so its columns are not checked.
   - `check-host-config.sh` discovery stops with "could not read" when a tracked YAML Ain't Markup Language (YAML) file has an unstaged deletion (a false block, not a pass); the kind probe misses `kind : Cluster` and JavaScript Object Notation (JSON) or flow forms.
   - The Bash guard's `cp` rule also blocks copying hooks out of `.githooks/` (a false positive).

9. **Dev container review findings recorded, not fixed (D2 gate, 2026-12-02).**
   - The image build ignores a `.dockerignore` next to the Dockerfile: with features, the Dev Containers command-line interface (CLI) builds from a generated Dockerfile, so the whole repository root is the build context (only the two install scripts are copied into the image). A root `.dockerignore` would also apply to the Spec 2 application builds, so it was not added; decide before any `COPY` of more than named files.
   - The PostgreSQL Global Development Group (PGDG) key check compares the first key fingerprint in the downloaded file; it does not assert that the file holds exactly one key.
   - `post-create.sh` checks that each tool is on `PATH` and prints its version; it does not compare versions with the pins, and a missing `vector.control` prints no version instead of failing.
   - Not pinned: Ubuntu packages (jq, gawk, busybox, bubblewrap, socat), the PostgreSQL 18 minor version, and the Claude Code CLI, which the official `claude-code` feature installs at its latest version (the spec requires the feature; it has no version option).
   - `with-test-db.sh` stops the server only when `pg_ctl` reported a start; a start that times out while the server keeps starting leaves it running until its own lock-file check stops it. On a signal it waits for the test command to finish before cleaning up.
   - `post-create.sh` checks that git ignores host configuration; it cannot check Secure Shell (SSH) or GNU Privacy Guard (GPG) agent forwarding, which happens when Visual Studio Code (VS Code) attaches (Spec 2 A0 checks the attached session).
   - The `vscode` user in the base image has passwordless `sudo`. "Unprivileged" in [ADR 0002](adr/0002-dev-container-topology.md) means no Docker privileges; decide whether to keep `sudo`.
   - The [development guide](development.md) table of contents lists top-level sections only.
10. **Spec wording for Git credential isolation.** Spec 1 D2 asks to turn off Git credential sharing, agent forwarding and `.gitconfig` copying with the Dev Containers setting names, and to list user-only settings as manual steps. Those settings are machine-wide, so the dev container neutralizes the same things for this project instead (Manual steps below). Update the spec text if you agree.
11. **Azure Model Context Protocol (MCP) server permissions (D3 gate, 2026-12-02).** The development guide's Azure MCP instructions add the server with full access, and the `az` ask rules do not cover MCP tool calls. Options for the deployment phase: start the server in its documented read-only mode (Azure MCP server start parameters; confirm the flag name then), add an `ask` rule for `mcp__azure` tools in local settings, or both. Also unconfirmed: the default scope when adding a server through `/mcp` in the VS Code extension (the guide uses `claude mcp add`, which defaults to local scope).
12. **Mermaid rendering inside the dev container (D4, 2026-12-02).** mermaid-cli needs a headless Chromium, so it runs from its pinned image through `scripts/dev/run-tool.sh`, which needs Docker. The dev container has no Docker and no mermaid-cli, so a gate run inside the container cannot render Mermaid locally; `docs.yml` renders every diagram after a push. Options: add mermaid-cli and a pinned Chromium to the image, run the Mermaid check from the host, or rely on CI for diagrams.
13. **CI scripts outside the guard-file lock (D4, 2026-12-02).** `guards.yml` calls `scripts/ci/select-commits.sh` and `scripts/ci/scan-commits.sh`. The Spec 1 D6 lock list names `guards.yml` but not these scripts, so after the hand-off a sandboxed command could change what CI checks without touching a locked file. CI still runs the committed version, which a reviewer sees in the diff. Options: add both scripts to the D6 lock list, or accept the gap. This also contradicts [ADR 0001](adr/0001-shared-guard-scripts.md)'s driver that nothing outside the lock may change what is enforced; if the gap is accepted, amend the ADR to state the exception.
14. **CI review findings recorded, not fixed (D4 gate, 2026-12-02).**
   - `docs.yml` passes a file with a Mermaid fence written with a space ("``` mermaid") to mermaid-cli; if mermaid-cli's Markdown pattern does not match that form (unverified), the block is not rendered and the step passes. Fix: reject that form like the tilde fence, or require each file to produce at least one diagram.
   - `docs.yml` reads the file list with process substitution, so a failing `git ls-files` would check no files and pass. Fix: write the list to a file first.
   - `guards.yml` pins Node.js 26.14.0 separately from `.devcontainer/devcontainer.json`; `test-guards.sh` does not compare them. Fix: add the Node.js pin to its pin check.
   - `docs-external-links.yml` passes no GitHub token to lychee, so its github.com links may be rate-limited and appear as failures in the weekly report.

## Manual steps

1. **Approve the project Model Context Protocol (MCP) server.** When you start an interactive Claude Code session in this repository, Claude Code asks you to approve `microsoft-learn` from `.mcp.json`; approve it, then run `/mcp` and check that it shows as connected. If you dismissed or rejected the prompt, run `claude mcp reset-project-choices` and start a new session. Spec 1 D3 checked the endpoint with an MCP `initialize` request.

No settings changes are required. The dev container keeps host Git configuration, Git credentials and the SSH agent out for this project only, with no change to VS Code user settings ([ADR 0002](adr/0002-dev-container-topology.md)):

- `containerEnv` sets `GIT_CONFIG_GLOBAL=/dev/null` and `GIT_CONFIG_NOSYSTEM=1`, so git in the container ignores a copied `.gitconfig` and any credential helper the Dev Containers extension adds to the global or system configuration; only the repository's own configuration (`user.name`, `user.email`, the hooks path) applies. `post-create.sh` checks this.
- `remoteEnv` clears `SSH_AUTH_SOCK` for VS Code's processes in the container.
- `.vscode/settings.json` turns off the editor's Git credential sharing (`git.terminalAuthentication`, `github.gitAuthentication`).
- The container has no Docker, so the Docker credential helper has nothing to serve.

What remains, checked by Spec 2 A0 in the attached session: whether the SSH agent socket still reaches processes that `remoteEnv` does not cover, and the GPG agent socket, which the extension forwards because the image has `gpgconf` (the Azure CLI, GitHub CLI and Node.js features need it while they install). With no signing configuration in effect, nothing in the container uses the GPG agent; checkpoint commits are unsigned.

The extension's own settings (`dev.containers.copyGitConfig`, `dev.containers.gitCredentialHelperConfigLocation`, `dev.containers.dockerCredentialHelper`, `dev.containers.forwardWSLServices`) would stop the forwarding at the source, but their scope is machine or application, so they apply to every project; they are not needed for this one.

## Related

- [Development guide](development.md)
- [specs/README.md](../specs/README.md)
