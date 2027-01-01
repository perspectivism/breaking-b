# Model change

**Alert** `ModelChange`, warning: the deployed embedding model, or its version, differs from the one the search index was built with. This is also the procedure for model retirement and embedding migration (AI-13).

Abbreviations: artificial intelligence (AI).

## What it means

Embeddings from different models cannot be compared, so semantic matching stops and search uses text and fuzzy matching until a matching index is ready. Only searches notice the mismatch, so the alert fires at the first search after the change and keeps firing for at least an hour after the last mismatched one; with no searches, **Status** still shows the deployed version.

## Check

1. **Status** in administration: the deployments of each role and their versions.
2. The **AI** dashboard: embedding model mismatches per hour.

## Fix

- The change was intended, or the old model was retired: a new index is built within the hour, or at once with the command `ai embed` ([how to run it](../data-pipeline.md#run-a-command-yourself)); **Status** shows how far it is. Searches keep using the old index until the new one is complete; the old one is kept 7 days.
- The change was not intended: put the previous model version back in Foundry, and pin it against automatic upgrades where the deployment type allows.
- The new index is worse: the command `ai embed rollback` ([how to run it](../data-pipeline.md#run-a-command-yourself)) returns to the previous index within its 7 days, with the previous model deployed.

## Related

- [Search by meaning](../search.md#by-meaning)
- [Runbooks](README.md)
