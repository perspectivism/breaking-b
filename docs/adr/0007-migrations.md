# 0007: DbUp with an advisory lock for migrations

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** DB-05; B2, B12, F1

## Context and problem statement

Migrations are written in Structured Query Language (SQL) and run as a Kubernetes Job before each rollout. DB-05 requires the tool to be tested on .NET 10, on upgrades, and with two Jobs at once.

## Considered options

1. DbUp, with a PostgreSQL advisory lock
2. DbUp alone
3. Entity Framework Core migrations: not SQL-first, and needs a mapper the project does not use

## Decision outcome

Option 1: `dbup-postgresql` (MIT), one transaction per script, run by the `migrate` command while its own connection holds an advisory lock, taken by polling `pg_try_advisory_lock`.

**Test, 2026-12-08:** `dbup-postgresql` 7.0.1 on .NET 10 and PostgreSQL 18.7, with Npgsql 10.0.1 and again with 11.0.0. Results were the same:

| Case | Result |
| --- | --- |
| Fresh database; second run; upgrade; second run | Each script applied once |
| A script that fails halfway | Rolled back; nonzero exit |
| Two runners at once, no lock (3 fresh, 3 upgrades) | One runner failed every time; the database was correct |
| Two runners at once, with the lock (same 6) | Both succeeded; each script applied once |

This tests the tool with sample scripts. The upgrade test against a real previous release runs once one exists (K8S-03).

The lock must be polled. Waiting inside `pg_advisory_lock` while the other runner builds an index concurrently made PostgreSQL report a deadlock and stop the build; polling did not (tested the same day with `psql`). The table above used the waiting form, with no such index; B2 repeats it with polling, as automated tests (`tests/BreakingB.Database.Tests`).

**Rules**

- A published script is never edited; a fix is a new script.
- Expand, then contract: a release only adds, and removes a thing once no supported version uses it. The previous version therefore runs on the newer schema.
- A statement that cannot run in a transaction, such as a concurrent index build, gets its own script, safe to run again. `migrate` runs these as a separate DbUp pass without a transaction, in order with the rest.
- A statement may take as long as it needs, up to the Job's own deadline: converting a large table takes longer than a query may (2026-12-31).
- The wait for the lock is limited; a runner that cannot get the lock fails, and the Job retries.

**Recovery**

| Situation | Do |
| --- | --- |
| A script fails | The old version still serves, and nothing was applied (a script without a transaction may leave part, such as an invalid index, which its next run removes): fix forward with a corrected release |
| The application is bad, the schema is fine | Roll the chart back; keep the schema |
| A script committed a wrong schema, data intact | Fix forward with a new script |
| A script destroyed or corrupted data that cannot be reloaded | Restore to a point in time before it |

Prices can be reloaded from the archive, so damage to them alone never needs a restore.

### Consequences

- Good: plain SQL, reviewed as written; no down scripts to maintain.
- Bad: a removal takes two releases.
- Bad: the lock needs a direct connection, so never a transaction pooler.

## Related

- [Operations](../specification/operations.md)
- [0006: PostgreSQL](0006-postgresql.md)
