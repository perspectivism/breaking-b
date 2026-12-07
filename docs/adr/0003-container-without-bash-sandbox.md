# 0003: No Bash sandbox inside the dev container

- **Status:** Accepted
- **Date:** 2026-12-07
- **Affected scope:** Spec 1 D2; Spec 2 A0

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

`.claude/settings.json` turns on Claude Code's Bash sandbox. In the dev container, bubblewrap cannot create a namespace, and in a signed-in session on 2026-12-07 every Bash command failed, with no fallback to running unsandboxed. Agents could not build, test or commit there. Spec 2 A0 leaves the choice to the maintainer.

## Considered options

1. Turn the sandbox off in the container only, with the container as the only wall
2. Loosen the container's security settings so bubblewrap works
3. Leave it as is, with no Bash commands from agents in the container

## Decision outcome

The maintainer chose option 1. Option 2 would weaken the container's isolation from the host kernel; option 3 stops the work.

- The image installs `.devcontainer/claude-managed-settings.json` as `/etc/claude-code/managed-settings.json` with `sandbox.enabled: false`. Managed settings override project settings ([Claude Code settings documentation](https://code.claude.com/docs/en/settings), retrieved 2026-12-07). The project's `.claude/settings.json` is unchanged, so the sandbox stays on for the host.
- The image removes the `vscode` user's passwordless `sudo`, and `scripts/dev/post-create.sh` fails if it works.
- The permission rules, `guard-bash.js` and the git hooks still apply. Bash is not approved wholesale.

### Consequences

- Good: agents can build, test and commit in the container, with its Docker security settings unchanged.
- Bad: Bash commands there have no guard-file write locks, secret-path read blocks or network filter. Permission rules match commands; they do not contain them.
- Bad: any command there can read the Claude Code and Codex sign-ins in the configuration volumes, and nothing filters where it sends them.
- Bad: the repository, including `.git/config`, is shared with the host. A command in the container can change files that later run on the host, so the maintainer reviews them first ([development guide](../development.md#no-bash-sandbox-in-the-container)).

## Related

- [ADR 0002: Dev container topology](0002-dev-container-topology.md)
- [Development guide](../development.md#no-bash-sandbox-in-the-container)
- [Spec 2 A0](../../specs/02-application/spec.md#27-milestones)
