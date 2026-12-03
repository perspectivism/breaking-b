# Starter prompt: Spec 2 (Breaking B)

Paste everything below the line into Claude Code, started **inside the dev container**. Use the same prompt to start, to resume after an interruption, and to continue after you deploy to Azure.

`PAUSE_AFTER_SPEC=true` stops after the technical specification (milestone A3), so you can review it and answer license requests before any code is written. Set it to `false` to run straight through.

---

PAUSE_AFTER_SPEC=true

You are building Breaking B.

1. Read `AGENTS.md`, then `specs/README.md`, then section 0 and the table of contents of `specs/02-application/spec.md`. Read further sections as each milestone requires (section 27 lists them).
2. Check `specs/02-application/progress.md`:
   - **Missing (not started):** start at milestone A0.
   - **Any other status except `COMPLETE`:** first run the resume procedure in section 29 exactly (read progress, verify the last checkpoint commit, run the checks that apply, report uncommitted and untracked work, then complete or stash-and-redo the interrupted step) before writing anything new. Then:
   - Read my decision lines in `progress.md` (`License accepted`, `License denied`, `Host test: passed`) and act on new ones as section 29 says.
   - **`IN_PROGRESS`:** continue from the recorded step.
   - **`PAUSED_AFTER_SPEC`:** continue with B1 only if `PAUSE_AFTER_SPEC=false` above or `progress.md` contains the maintainer's line `Approved: continue to B1`; apply any feedback written there or in this message. Otherwise remind me how to approve and stop.
   - **`AWAITING_HOST_TEST`:** continue only if `HEAD` is the recorded F1 candidate and my `Host test: passed <commit>` line and `.tmp/host-test-result.json` both name it and report a pass; then set `AWAITING_DEPLOYMENT` without any tracked edit. If the test failed, fix the cause, commit a new candidate and stop again at `AWAITING_HOST_TEST`. Otherwise remind me what to run and stop.
   - **`BLOCKED`:** read the blocker and the answer written under it (or in this message). Continue only if it is resolved; otherwise explain what is still needed and stop.
   - **`AWAITING_DEPLOYMENT`:** check the Phase P preparation list in section 27 (I have published a release, deployed it, and signed in to a dedicated test subscription with a budget alert). Ask me to confirm and for the app's Uniform Resource Locator (URL); after I confirm, use only read-only Azure commands to verify the prerequisites and the deployment. Then run the Phase P milestones, including the deployment scenario test plan, on deployments you create. Ask for approval per batch of Azure-changing commands, and tear down everything you create.
   - **`COMPLETE`:** print the summary from `progress.md` and stop.

Run every milestone to completion without stopping for approval, except the stop points defined in the spec (`PAUSE_AFTER_SPEC`, `BLOCKED`, `AWAITING_HOST_TEST`, `AWAITING_DEPLOYMENT`). At the end of each milestone run the gate in section 28 (every check that applies from that milestone), including the independent review subagent; continue only when the gate passes. Update `progress.md` before and after every step. Commit locally at each passed gate with `checkpoint: <id> <name>`.

Constraints for this run:
- Do not push, add remotes, or create GitHub repositories, pull requests or releases.
- Do not run `az login`; I sign in myself. Before Phase P, build Azure features against fakes, recorded responses, `az bicep build` and Helm validation; the dev container has no Docker, so the Docker and `kind` tests run on my machine at `AWAITING_HOST_TEST`. In Phase P, ask before any command that changes Azure, and never change or tear down my own deployment.
- Never commit Current Procedural Terminology (CPT) content (including CPT modifiers); public tests, fixtures, docs and screenshots use Healthcare Common Procedure Coding System (HCPCS) Level II only.
- Never invent expected prices, Centers for Medicare & Medicaid Services (CMS) facts, URLs or performance and cost numbers. Verify with current official sources (Microsoft Learn Model Context Protocol (MCP), cms.gov); record what cannot be verified.
- Never accept American Medical Association (AMA), X12 or other license terms; ask me at the stop points in section 0 and act only on my `License accepted` lines. Never use X12-licensed sources or tools ([EDI-04]).
- Never bypass hooks, weaken `.claude/settings.json`, or add artificial intelligence (AI) attribution to commits.
- Keep docs in sync with code in the same commit.
