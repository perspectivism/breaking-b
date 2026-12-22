# 0058: Deploy from your own terminal, with the bash macOS ships

- **Status:** Accepted; partly superseded by [ADR 0061](0061-deploy-scripts-need-bash-5.md)
- **Date:** 2026-12-21
- **Affected scope:** DEP-01, DEP-04, DEP-05, DEP-07, TDN-01, CI-01

## Context and problem statement

The docs named Azure Cloud Shell as the place to run `deploy.sh`. Cloud Shell ends a session after 20 minutes without typing, without warning ([Cloud Shell FAQ](https://learn.microsoft.com/azure/cloud-shell/faq-troubleshooting#is-there-a-time-limit-for-cloud-shell-sessions), retrieved 2026-12-21). `deploy.sh` asks nothing once the plan is confirmed, its Azure step takes about 20 minutes by its own estimate, and it can then wait up to 30 more for Flux. A session that ends leaves the deployment running in Azure but skips the steps after it: group role assignments, the certificate import, the wait for Flux and the summary. A certificate file used there, private key included, stays in Cloud Shell's file share.

Running from your own terminal had obstacles of its own:

- The release's `deploy.sh` required Bicep, though it carries its template already built.
- A missing tool was reported one at a time.
- The bash that macOS ships, 3.2, could not run the release's `deploy.sh` or `teardown.sh`: the bundler wrapped each one's help in a here-document inside `$( )`, which bash 3.2 misparses when the text holds an apostrophe or a parenthesis. The version check also used `sort -V`, which macOS's `sort` may lack.
- Git Bash on Windows turns an argument that starts with `/` into a Windows path before the Azure command-line interface (CLI), a Windows program, receives it ([MSYS2](https://www.msys2.org/docs/filesystem-paths/#automatic-unix-windows-path-conversion) and [Microsoft Learn](https://learn.microsoft.com/gaming/gdk/docs/tools/xbox-cli/commands/playfab/api?view=gdk-2610#running-from-git-bash-on-windows), retrieved 2026-12-21), and every Azure resource ID starts with `/`.

## Considered options

1. **Keep Cloud Shell as the primary place.**
2. **Recommend your own terminal; require bash 4 or later.** On macOS that adds `brew install bash`.
3. **Recommend your own terminal and support the bash macOS ships; keep Cloud Shell as the option that needs nothing installed.**

## Decision outcome

Chosen: option 3, decided by the maintainer. The Azure CLI itself needs no particular shell; only these scripts' syntax depended on bash 4, and the fixes were small.

- **Tools:** `deploy.sh` needs bash, the Azure CLI, jq and curl; no Docker, editor or clone. It names every missing tool at once with its install command, from Microsoft Learn and jq's site. Bicep is checked only when the template still has to be built.
- **Systems:** Linux, macOS with its bash 3.2 and BSD tools (bash 5 since [decision 0061](0061-deploy-scripts-need-bash-5.md)), and Windows Subsystem for Linux (WSL). Git Bash is refused with a pointer to WSL.
- **A run that stops:** before the deployment, `deploy.sh` prints the `--after-deployment` command that finishes it; run too early, that command says to wait. `teardown.sh` prints its own command again before deleting. In Cloud Shell, found by its `ACC_LOCATION` variable, both warn of the 20-minute limit.
- **Tests:** `BB_TEST_BASH` runs the deploy script tests with another bash; CI runs them on a standard macOS runner with `/bin/bash` (Homebrew's bash, in a workflow of its own, since decision 0061), free in a public repository ([GitHub Actions billing](https://docs.github.com/en/billing/concepts/product-billing/github-actions), retrieved 2026-12-21).

### Consequences

- Good: no install step beyond the four tools, and a closed terminal no longer leaves a deployment unfinished without a way back.
- Good: the private key stays on the operator's machine.
- Bad: the scripts must keep to bash 3.2 and BSD tools; the macOS job catches a change that does not.
- Bad: releases up to v0.1.0 still carry the `deploy.sh` and `teardown.sh` that bash 3.2 cannot run.

## Related

- [Deploy to Azure](../deployment/azure.md)
- [Decision 0014: hosting on Azure Kubernetes Service (AKS)](0014-aks-hosting.md)
- [Teardown](../deployment/teardown.md)
