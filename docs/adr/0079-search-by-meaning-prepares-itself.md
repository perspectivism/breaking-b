# 0079: Search by meaning prepares itself and shows its progress

- **Status:** Accepted
- **Date:** 2026-12-30
- **Affected scope:** AI-02, AI-10, ADM-06, SCL-13

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

Search by meaning needs an embedding of every description and manual passage before it can answer. The step that makes them, `ai embed`, ran hourly in a cluster and not at all in Docker Compose, where someone had to know the command. It stopped at Microsoft Foundry's first refusal over the limit of tokens a minute, and nothing told an Admin whether it had begun, how far it was or why it had stopped.

## Considered options

1. **Document the command and run it by hand.**
2. **Prepare it from the API process.** The API's identity may not write what ingestion owns, and each pod would try.
3. **Run it from the ingestion unit whenever it is due, with its state in the database.**

## Decision outcome

Option 3.

- **When it is due** is one view, `search.embedding_due`: AI was turned on, or a release, a document, an upload, a license or an AI permission changed since the last run began; a run stopped with its process, or on a problem 10 minutes ago; and each hour, which finds a new model version and deletes what may no longer be kept.
- **Who starts it.** In Docker Compose, `ingest watch` looks every 15 seconds, beside loading data, so neither waits for the other. In a cluster with Kubernetes Event-driven Autoscaling (KEDA), a ScaledJob reads the view, as another does for data requests; without KEDA, a CronJob runs `ai embed due` every 5 minutes. A database lock lets one run go at a time.
- **At Foundry's limit it waits**, as long as Foundry asks and at most a minute, sends smaller calls and goes on. After 10 refusals in a row it stops, says so, and is due again 10 minutes later. Each batch is saved as it arrives, so nothing is sent twice.
- **What an Admin sees.** `search.embedding_run` holds one row: the state, and the characters to do and done. **Status** and **Settings → AI features** show the part done and, once the run has a speed of its own, about how many minutes are left; then that it is ready, or why it stopped. Progress counts characters, not texts, because a passage is far longer than a description.
- **Its own limit.** `ai-setup.sh` and `deploy.sh` give the embeddings deployment 500 thousand tokens a minute, or what the quota has left. The other roles get 100 on a local instance and 30 to 100 by size in Azure. A limit costs nothing; only the tokens used do.

### Consequences

- Good: turning AI on is the only step, in Docker Compose and in Azure, and search by codes and words goes on meanwhile.
- Good: new data and changed permissions reach search by meaning within minutes, not at the next hour.
- Bad: the autoscaler asks the database one more small question every 15 seconds.
- Bad: the time left is an estimate from the run so far, and a limit reached later makes it longer.

## Related

- [Search by meaning](../search.md#by-meaning)
- [Decision 0032: database sign-in](0032-database-sign-in.md)
- [Decision 0029: signing in to Foundry from a local instance](0029-local-foundry-sign-in.md)
