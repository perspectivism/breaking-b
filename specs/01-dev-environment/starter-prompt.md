# Starter prompt: Spec 1 (dev environment)

Paste everything below the line into Claude Code, started in the repository folder on your machine (Windows Subsystem for Linux (WSL), Linux or macOS), after the bootstrap in `specs/README.md` (step 1). Use the same prompt to start and to resume after an interruption.

---

You are building the development environment for Breaking B.

1. Read `AGENTS.md`, then `specs/README.md`, then `specs/01-dev-environment/spec.md` in full.
2. If `specs/01-dev-environment/progress.md` exists, this is a **resume**: follow milestone D0's resume procedure for its status exactly (`IN_PROGRESS`: verify git state and the last checkpoint, run the guard tests, report uncommitted and untracked work; `BLOCKED`: continue only if the answer under the blocker resolves it; `COMPLETE`: print the hand-off message and stop) before writing anything new.
3. Otherwise start at milestone D0.

Run every milestone (D0 to D6) to completion. Claude Code asks for approval before each Docker, Dev Containers command-line interface (CLI) (`npx --yes @devcontainers/cli@0.91.0`) and `scripts/dev/run-tool.sh` command, because they run outside the Bash sandbox, and after D6 before edits to the protected guard files; otherwise do not stop for approval. D0 only checks and records; from D1, run the gate in section 4 of the spec at the end of each milestone, including the independent review subagent, and continue only when it passes. Update `progress.md` before and after every step. Commit locally at each passed gate with `checkpoint: <id> <name>`.

Constraints for this run:
- Do not push, add remotes, or create GitHub repositories, pull requests or releases.
- Do not run `az login` or touch Azure.
- Do not install host system packages or change host configuration; record a blocker instead.
- Do not run `git init` or change `core.hooksPath`; the maintainer did that in the bootstrap.
- Never bypass hooks or weaken `.claude/settings.json`. Never add artificial intelligence (AI) attribution to commits.
- Verify versions and settings from current official sources, not memory, and pin them.

Stop when D6 is complete and print the hand-off message from the spec.
