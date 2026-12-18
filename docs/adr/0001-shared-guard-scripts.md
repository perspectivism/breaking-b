# 0001: Shared guard scripts for hooks and continuous integration

- **Status:** Accepted
- **Date:** 2026-12-02
- **Affected scope:** Spec 1 D1, D4, D6 (guard lock); Spec 2 milestones that run or change the guards, the host test (Spec 2 K8S-03) and its use of `check-host-config.sh`

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Decision drivers](#decision-drivers)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

The starter git hooks held every guard rule inline. Continuous integration (CI) must run the same checks on every pushed commit, and the dev container, the maintainer's machine and CI must agree on what is blocked. How should the guard logic be shared, what exactly do the checks read, and how do they behave when a tool they need is missing or fails?

## Decision drivers

- One implementation of each rule, so the hook and CI cannot drift
- Fail closed: a check that cannot run blocks
- What is scanned is what is committed: nothing outside the index or the commit (working-tree files, diff drivers, attributes) may change it
- The Spec 1 D6 lock names each enforcement file; nothing it does not name may change what is enforced
- Portability: bash 4.4 and any Portable Operating System Interface (POSIX) awk (mawk, gawk, busybox)

## Considered options

1. Self-contained scripts in `scripts/guards/`, each with a staged mode (hooks) and a per-commit mode (CI); the hooks become thin wrappers
2. The same scripts sourcing a shared helper library
3. Keep the logic in the hooks and have CI call the hooks

## Decision outcome

Chosen option 1.

- `check-files.sh`, `check-cpt.sh`, `check-personal.sh` and `check-commit-msg.sh` take `--staged` (or a message file) for the hooks and `--commit <sha>...` for CI. Commit mode compares each commit with its first parent (the empty tree for a root commit), so material added in one commit and removed in a later one is still found.
- No shared library: a sourced helper would be an enforcement file outside the D6 lock. Each script repeats the few lines of git plumbing it needs.
- `check-personal.sh --commit` checks content only. Commit identity and the local username and hostname heuristics apply only on the committing machine (AGENTS.md, Personal information).
- `check-host-config.sh` parses JavaScript Object Notation (JSON) with `jq` and YAML Ain't Markup Language (YAML) with `yq` (mikefarah v4, pinned in `scripts/dev/install-host-tools.sh` and installed in the dev container). A missing `jq`, `yq`, `docker` (for `--compose`) or `helm` (for `--helm-chart`) exits with an error; it never passes silently. `devcontainer.json` must be strict JSON (no comments) so it can be parsed without a parser for JSON with comments.
- Every scan fails closed: if `git`, `awk`, `grep` or `jq` cannot run, or a file cannot be listed or read, the check blocks. The hooks block if a guard script is missing, or if a guard script or hook differs from its staged version, so the checks that run are the ones the commit records.

**What the checks read.** Changes are listed with diff plumbing (`git diff-index --cached` for the index, `git diff-tree` for a commit), including type changes such as a file turned into a symlink. Content is read by object identifier (ID) (`git cat-file`), and the added lines that the personal-information check scans come from plumbing diffs with `--text` and no external diff or text conversion. A file is binary when its first 8000 bytes hold a NUL byte, judged from the content alone; binary files are skipped ([open items](../open-items.md)). A trailing carriage return is ignored, so Windows line endings change nothing. So `.gitattributes`, `.git/info/attributes`, `diff.external`, `GIT_EXTERNAL_DIFF` and text-conversion drivers cannot hide a file, and the hook sees the index git is committing (`GIT_INDEX_FILE`, as for `git commit -a`).

**Secret scan.** The pre-commit hook exports the staged blobs to a private temporary directory and runs `gitleaks dir` on that export with the staged `.gitleaks.toml` (the default rules if none is staged) passed with `--config`, an ignore path with no `.gitleaksignore`, and `--ignore-gitleaks-allow`. The Docker fallback mounts only the export and the configuration, read-only, with no network, and runs no git; the path-specific `safe.directory` the starter fallback needed for its in-container git therefore no longer applies. In CI, `scripts/ci/scan-commits.sh` does the same for each commit: it exports the files the commit adds or changes against its first parent and scans them with that commit's `.gitleaks.toml`, after checking that the native gitleaks is the pinned version.

Rules added beyond the starter hooks, all stricter, none looser:

- Modifier fields named with a number (`modifier1` to `modifier4`, `modifier_2`) are checked like `modifier`, since claim layouts commonly number them.
- The Current Procedural Terminology (CPT) check also reads comma-separated values (CSV) fields with quoted commas, Markdown tables without leading pipes and `.markdown` files, labeled prose with punctuation between the label and the value (a registered sign, a parenthesis), "modifier" followed by a hyphen and a value, YAML keys followed by a comment before their list, every value in a labeled prose list ("modifiers RT and ..."), and a value followed by a period. Its stream headers carry a random ID per run, so file content cannot pose as a header.
- The pre-commit hook clears `GITLEAKS_CONFIG` and `GITLEAKS_CONFIG_TOML`, reads the configuration from the index, ignores inline `gitleaks:allow` comments and never reads a `.gitleaksignore`; `check-files.sh` blocks committing one. Exemptions belong in the reviewed `.gitleaks.toml`, for clearly synthetic fixtures only.
- `check-host-config.sh` scans every text file of a Helm chart for non-deterministic functions (also `ago`, `encryptAES` and `.Capabilities`), flags a dev container `initializeCommand` (it runs on the host) and checks the Compose files a dev container names. It also rejects ports published on all interfaces (Compose services, including ports with no published value, dev container `runArgs` and `appPort`, and kind port mappings) and a kind application programming interface (API) server address beyond loopback, following Spec 2 LOC-01 (ports on `127.0.0.1` only). It renders Compose as `docker compose up` would (the default override file and every profile), and rejects Compose `env_file` and build contexts outside the repository and networks named `host`. Rendering reads `env_file` files and drops their paths, so it checks those paths in the Compose files themselves first (`--compose-source`, which the host test runs before it renders). Pod templates include KEDA `ScaledJob` jobs. Discovery renders a chart once with each of its `tests/values-*.yaml` files, since a chart that needs deployment values does not render without them.
- The commit-message check reads the message as the hook receives it, before git's cleanup: comment lines count for attribution, and below a scissors line only diff-shaped lines are skipped (git drops that part only for `git commit -v`).
- `.claude/hooks/guard-bash.js` also blocks `cp`, `install`, `ln`, `dd`, `tee`, `sed -i`, `perl -i` and `find -delete` or `-exec` on `.githooks/`, any `chmod` of a hook other than a pure `+x`, git alias definitions, adding or changing remotes in any form (including `remote.<name>.url`), `send-pack`, `git am`, and naming a stash commit outside `git stash list|show|pop|apply|drop` (a stash commit merged or picked onto a branch never ran the hooks). It is a boundary heuristic; CI (Spec 1 D4) checks every pushed commit as the backstop.

### Consequences

- Good: the hooks and CI run identical code; tests exercise the scripts directly and through real commits.
- Good: every enforcement file is a named file the D6 lock can protect.
- Good: working-tree files and local git settings cannot change what the guards see.
- Bad: a few lines of git plumbing are repeated across four scripts and the hook.
- Bad: gitleaks scans whole staged files rather than only added lines, so a secret already in a file reappears when the file changes (none is expected: every earlier commit was scanned).
- Bad: contributors who run `check-host-config.sh` on their own machine need `jq` and `yq`; `scripts/dev/install-host-tools.sh` installs the pinned `yq`.

## Related

- [Spec 1 D1](../../specs/01-dev-environment/spec.md#d1-repository-and-guards)
- [Development guide](../development.md)
- [Open items](../open-items.md)
