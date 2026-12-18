# Specs: how Breaking B is built

Breaking B is built spec-first by an artificial intelligence (AI) coding agent working through two specifications. This document is the runbook for running them. The roles it refers to (maintainer, operator, Admin, User) are defined in [Spec 2, section 1](02-application/spec.md#1-product-objectives).

## Contents

- [Before you start](#before-you-start)
- [Overview](#overview)
- [Step by step](#step-by-step)
- [Progress files and statuses](#progress-files-and-statuses)
- [Milestones and gates](#milestones-and-gates)
- [Resuming after an interruption](#resuming-after-an-interruption)
- [Azure sign-in phases](#azure-sign-in-phases)
- [What the agent will never do](#what-the-agent-will-never-do)
- [Related](#related)

## Before you start

| Need | Notes |
|---|---|
| Windows Subsystem for Linux (WSL) 2 with Ubuntu | Windows only; Linux and macOS work directly |
| Docker | Docker Desktop on macOS or Windows (on Windows, enable WSL 2 integration); Docker Engine or Docker Desktop on Linux. Docker runs on your machine only; the dev container has no Docker access |
| VS Code 1.121 or later | With the Dev Containers extension (and WSL on Windows); Mermaid preview is built in |
| git | |
| bash 4.4 or later | macOS ships 3.2; install a newer bash (for example with Homebrew) |
| bubblewrap and socat | Linux and WSL only: the Claude Code Bash sandbox needs both. Without them, Claude Code runs commands unsandboxed; `/sandbox` shows what's missing. Installed in step 1 |
| gitleaks (pinned version) | Installed in step 1 by `scripts/dev/install-gitleaks.sh`; the commit hook requires that version |
| kind, kubectl, helm and yq (pinned) | For the Kubernetes tests that run on your machine (Spec 1 D5, Spec 2 at `AWAITING_HOST_TEST`). Installed by `scripts/dev/install-host-tools.sh`, which Spec 1 creates; Spec 1 asks you to run it when needed |
| Node.js (LTS) | Spec 1 uses it to run the Dev Containers command-line interface (CLI) |
| Claude Code | On your machine, because Spec 1 runs before the container exists: the VS Code extension (it bundles Claude Code) or the command-line interface (CLI). The CLI is not required |
| GitHub account | For the no-reply commit email and, later, pushing and publishing releases |

Spec 1 checks these and stops with install instructions when one it needs is missing (the Kubernetes tools only from its D5). The Azure CLI isn't needed on your machine: it's in the dev container and in Azure Cloud Shell.

## Overview

| Spec | Runs where | Ends when |
|---|---|---|
| [01-dev-environment](01-dev-environment/spec.md) | Your machine (WSL / Linux / macOS), Claude Code in the repo folder | The dev container builds and validates. It stops and hands off. |
| [02-application](02-application/spec.md) | Inside the dev container | Everything that can be built and verified locally is done, including the Kubernetes test you run on your machine (`AWAITING_HOST_TEST`, then `AWAITING_DEPLOYMENT`). After you publish a release and deploy, the same prompt runs the post-deployment milestones to `COMPLETE`. |

[Yearly update](yearly-update/spec.md) is a reusable spec outside this sequence: run it each fall, inside the dev container, to prepare Breaking B for the next calendar year ([how you are reminded](../docs/development.md#yearly-update)).

Each spec folder is named by its number and what it delivers, for example `03-<feature>` for a later spec. Each spec has a `starter-prompt.md`. **The same starter prompt is used to start, resume after an interruption, and continue after deployment.** The agent reads the spec's `progress.md` to decide what to do.

```mermaid
flowchart LR
  A["Unpack starter files<br/>git init, activate hooks"] --> B["Run Spec 1<br/>(host)"]
  B --> C["Reopen in Container<br/>sign in to Claude Code<br/>(no az login)"]
  C --> D["Run Spec 2<br/>(container)"]
  D --> E{"progress.md status"}
  E -->|IN_PROGRESS / interrupted| D
  E -->|BLOCKED| F["Answer the blocker<br/>in progress.md"] --> D
  E -->|AWAITING_HOST_TEST| K["You review and run<br/>host-test.sh on your machine"] --> D
  E -->|AWAITING_DEPLOYMENT| P["You push and publish<br/>a release"] --> G["You deploy to Azure<br/>using the runbook"] --> D
  E -->|COMPLETE| H["Review decision records and progress.md<br/>push to GitHub"]
```

## Step by step

0. **Find your GitHub no-reply address** (GitHub: Settings > Emails) and turn on "Block command line pushes that expose my email". That setting is a supplementary backstop: GitHub checks only the author email of the most recent commit in a push. The commit hook is the main protection: step 1 sets the address and turns on the hook's check for this clone only (`git config --global` would change every repository on your machine).
1. **Unpack and bootstrap.** Unpack into your usual projects folder; on Windows, unpack inside WSL (for example `~/projects`), never under `/mnt/c`. Then initialize git and activate the hooks. Agents never change the hooks path, so this one step is yours.
   ```bash
   mkdir -p ~/projects && cd ~/projects
   # Windows (inside WSL); on Linux or macOS use the path of your download
   unzip "/mnt/c/Users/<you>/Downloads/breaking-b.zip"
   cd breaking-b
   git init -b main
   git config --local user.email "<id>+<username>@users.noreply.github.com"
   git config --local user.name "<name to show on commits>"   # for example your GitHub handle; the container does not copy your global Git config
   git config --local breakingb.requireNoreplyEmail true   # the hook blocks any other author or committer email
   git config --local breakingb.rejectAiAttribution true   # the hook blocks AI co-author trailers and attribution lines
   git config core.hooksPath .githooks
   # Claude Code's own attribution off, for this checkout only (host and dev container); contributors choose their own.
   if [ -e .claude/settings.local.json ]; then
     echo 'Add the "attribution" block to .claude/settings.local.json by hand; it already exists.'
   else
     printf '{\n  "attribution": { "commit": "", "pr": "", "sessionUrl": false }\n}\n' > .claude/settings.local.json
   fi
   chmod +x .githooks/* scripts/dev/*.sh
   scripts/dev/install-gitleaks.sh        # pinned and checksum-verified, into ~/.local/bin
   sudo apt-get install bubblewrap socat  # Linux and WSL only, for the Bash sandbox
   code .
   ```
   Open Claude Code in this folder once (the extension panel, or `claude` in a terminal), trust the folder when asked, run `/sandbox` and check that the sandbox is available (on Linux and WSL it lists any missing dependency), then close it. Spec 1's first milestone confirms that it actually enforces.
2. **Run Spec 1.** Start Claude Code in the repository folder in **auto** mode (the built-in starting mode in current versions; otherwise choose it in the extension's mode indicator, or run `claude --permission-mode auto`) and paste the contents of [`01-dev-environment/starter-prompt.md`](01-dev-environment/starter-prompt.md). Auto mode edits files and runs sandboxed commands without asking, after a classifier reviews each action; the project's `ask` rules still prompt you and its `deny` rules still block. If you'd rather approve each new network host yourself, use **Manual** mode with `/sandbox` set to auto-allow instead. It checks the bootstrap, writes and tests the guards, builds and validates the dev container, and commits locally. It never pushes. Stay nearby: it asks before each Docker and Dev Containers command, because those run outside the Bash sandbox (answer **Yes**, not "don't ask again": a saved allow rule makes D0 stop); it shows you the dev container files before the first build; and at D5 it may ask you to run `scripts/dev/install-host-tools.sh`. If D0 finds a Docker allow rule in your own Claude Code settings, remove it or accept it in `progress.md`. When it adds the Microsoft Learn Model Context Protocol (MCP) server, approve it the next time Claude Code asks.
3. **Optionally push.** Create the GitHub repository `breaking-b` and push. Enable secret scanning and push protection in the repository settings. Before merging any outside contribution: publish the contributor agreement as a GitHub Gist from the draft the Spec 2 agent hands you, set up CLA Assistant (the service that collects contributor license agreement signatures) with it (Spec 2 [LIC-02](02-application/spec.md#17-licensing)), and add a rule on `main` that requires the continuous integration (CI) checks and the CLA Assistant status before merging.
4. **Reopen in Container.** In VS Code: *Dev Containers: Reopen in Container*. Inside the container, sign in to Claude Code. **Do not run `az login`.**
5. **Run Spec 2.** Start Claude Code inside the container in `acceptEdits` mode (the extension's **Edit automatically** mode, or `claude --permission-mode acceptEdits`: file edits without prompts; the build needs no credentials). The Bash sandbox is off in the container ([ADR 0003](../docs/adr/0003-container-without-bash-sandbox.md)), so `/sandbox` auto-allow does not apply there; read [what to check first](../docs/development.md#no-bash-sandbox-in-the-container). Then paste [`02-application/starter-prompt.md`](02-application/starter-prompt.md), with `PAUSE_AFTER_SPEC=false` if you want it to run straight through without stopping for a review of the technical specification. Its first step checks the container, including that no Git credentials reach it, and stops if a check fails. It then writes the detailed technical specification, architecture decision records (ADRs) and threat model, and builds through every locally verifiable milestone.
6. **Run the host test.** When `progress.md` shows `AWAITING_HOST_TEST`, review the diff it lists (host scripts and their helpers, Dockerfiles, Compose files and the `kind` configuration; everything the first time), run `scripts/dev/host-test.sh` in a terminal on your machine, not inside the container, write `Host test: passed <commit>` in `progress.md` if it passed, and paste the starter prompt. If it failed, paste the starter prompt; the agent fixes the cause and asks you to run it again.
7. **Publish a release.** When `progress.md` shows `AWAITING_DEPLOYMENT`, push to GitHub, let CI pass, merge the release pull request release-please opens, and wait for the release workflow to publish images, the Helm chart and the release assets. Deployment needs them. If release-please opens no release pull request, push a commit whose message has a `Release-As: <version>` footer (the recovery path `docs/development.md` describes).
8. **Deploy.** Follow the deployment runbook `progress.md` points to. Sign in yourself as the runbook describes; inside the container, use `az login --use-device-code` if the browser sign-in does not work.
9. **Finish.** If you chose auto-allow in step 2, run `/sandbox` and switch back to regular permissions first, because some Azure command groups have no ask rule of their own. Then start Claude Code in **Manual** mode (choose it in the extension's mode indicator, or run `claude --permission-mode default`; plain `claude` can start in auto mode, where a classifier rather than you approves commands without an ask rule), so every Azure change asks, and paste the Spec 2 starter prompt again. By default the agent asks for approval per batch of Azure-changing commands; you can instead allow Azure commands for that session only. It confirms the deployment and runs the post-deployment milestones (smoke tests, load tests, real model evaluations, measured cost) on deployments it creates and tears down, then marks `COMPLETE`.
10. **Review and push.** Read the ADRs and the final `progress.md` summary, then push.

## Progress files and statuses

Each spec keeps `progress.md` in its own folder. It is a **local working log: gitignored and never committed** (the pre-commit hook blocks it). It survives container rebuilds because the repository folder lives on your machine. Anything that must persist lives elsewhere: decisions in ADRs, and open items for you in `docs/open-items.md` (committed). Because it is local, a run can only be resumed on the machine where it started.

| Status | Meaning | What you do |
|---|---|---|
| `NOT_STARTED` | No work yet (no `progress.md`) | Paste the starter prompt |
| `IN_PROGRESS` | Work underway or interrupted | Paste the starter prompt to resume |
| `PAUSED_AFTER_SPEC` | Spec 2 only, when `PAUSE_AFTER_SPEC=true`: the technical specification is written | Review `docs/specification/` and answer any license requests (Spec 2, section 0), then approve: set `PAUSE_AFTER_SPEC=false` in the prompt, or write `Approved: continue to B1` in `progress.md`, and paste the starter prompt |
| `BLOCKED` | The same blocker survived three attempts without progress, or information is missing | Read the blocker entry, write your answer under it (or say it in the prompt), paste the starter prompt |
| `AWAITING_HOST_TEST` | Spec 2 only: the F1 candidate is ready for the Kubernetes test on your machine | Review the listed diff, run `scripts/dev/host-test.sh` on your machine, write `Host test: passed <commit>` in `progress.md`, paste the starter prompt |
| `AWAITING_DEPLOYMENT` | Spec 2 only: all local work done | Publish a release, deploy using the runbook, then paste the starter prompt |
| `COMPLETE` | Finished; summary at the top of `progress.md` | Review and push |

`progress.md` records the current milestone and step, completed and next items, decisions (linked to ADRs), assumptions and gaps, and blockers. The agent updates it **before** starting each step and after finishing it, so even a session that dies mid-step leaves an accurate record.

## Milestones and gates

Milestones are checkpoints, not stopping points. At the end of each milestone the agent runs the **gate** defined in the spec. Development continues only after the gate passes; the agent opens it itself by passing every check. Your steps come only at stop points: `PAUSE_AFTER_SPEC` (if enabled), license decisions, `BLOCKED`, `AWAITING_HOST_TEST` and `AWAITING_DEPLOYMENT`.

A gate includes every check that applies at that milestone (the spec lists when each starts): builds and tests, accuracy tests, lint, secret and Current Procedural Terminology (CPT) scans, docs and link checks, the traceability check, and an **independent review subagent** that did not write the code. If a gate fails, the agent fixes the problem and reruns the whole gate. If the same problem survives three attempts without progress, the agent finishes any other work in the milestone, checks again, and marks `BLOCKED` only if it's still stuck. It never starts the next milestone on a failed gate.

Each passed gate ends with a local commit: `checkpoint: <milestone id> <name>`.

## Resuming after an interruption

Usage limits, a closed laptop and crashed sessions are all handled the same way.

1. **Wait for your usage limit to reset**, if that is what stopped the run.
2. **Start a fresh Claude Code session** in the same place (inside the dev container for Spec 2) and **paste the same starter prompt.** It detects `progress.md` and resumes. A fresh session is preferred because the old one's context was nearly full. Alternatives: the extension's **Session history** button, or in the CLI `claude --continue` (most recent session) and `claude --resume` (pick one).
3. **The agent verifies state before writing anything:** it reads `progress.md`, confirms the last checkpoint commit matches, runs the checks that apply, and checks for uncommitted and untracked changes from a session that died mid-step.
4. **If it finds half-finished work**, it reports it and either completes that step or sets the step's files aside, naming them (`git stash push --include-untracked -- <paths>`), and redoes the step from the last checkpoint. Before Spec 1's first commit there is nothing to stash against, so it finishes the step in place. Nothing is discarded silently.

You can check progress any time by opening `progress.md`.

## Azure sign-in phases

| Phase | Sign-in | Why |
|---|---|---|
| Build (Spec 1 and Spec 2 local milestones) | **None.** Do not run `az login` in the container. | The agent builds against fakes and recorded model responses. With no credentials it cannot touch Azure, even by accident. |
| Optional real-model evaluation (any time the agent is not running, once B10 is done) | You, via `scripts/ai-setup.sh`: provisioning needs an account that can create resources and assign roles; the local instance then runs as a separate account that holds only the model-calling role on one Foundry resource | Evaluations run against real models. Adding a role does not limit an account's other permissions, so only the separate runtime account keeps the instance's access narrow. Run `az logout` before continuing an autonomous run. |
| Deployment and post-deployment milestones | You, with `az login`, in a **dedicated test subscription with a budget alert** | You publish a release and run the first deployment. The agent then runs the deployment scenario tests on deployments it creates, with your permissions, asking for approval per batch of Azure-changing commands, and tears down what it creates. It never changes your deployment. Checks that stay with you: the Cloud Shell one-liner, browser sign-in with multi-factor authentication (MFA), and interactive MCP sign-in. |

The Microsoft Learn MCP server needs no sign-in. Add the Azure MCP server only for the deployment phase (`/mcp` in the extension or `claude mcp add`, local scope).

## What the agent will never do

- Push, add remotes, or create repositories, pull requests or releases
- Accept license terms on your behalf
- Deploy or delete Azure resources without being asked in that session
- Read or commit secrets, bypass or disable git hooks, or run `az login`
- Add AI attribution to commits (in clones with the step 1 opt-in)
- Commit CPT content, or invent expected prices

See [AGENTS.md](../AGENTS.md) for the full rules.

## Related

- [AGENTS.md](../AGENTS.md)
- [Spec 1: dev environment](01-dev-environment/spec.md)
- [Spec 2: Application](02-application/spec.md)
- [Yearly update](yearly-update/spec.md)
- [Development guide](../docs/development.md) (created by Spec 1, extended by Spec 2)
