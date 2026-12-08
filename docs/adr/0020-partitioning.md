# 0020: No table partitioning yet

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** SCL-14, DB-03; B2, B9, B12

## Context and problem statement

SCL-14 asks whether to partition job tables by date, for cheap deletion, and reference tables, if measurements justify it.

## Considered options

1. No partitioning
2. Job tables by date
3. Reference tables by release as well

## Decision outcome

Option 1. Jobs are deleted one owner's job at a time as well as by age, so dropping a day's partition would not replace row deletion. Job data lasts 24 hours by default, which keeps the tables small. Reference tables have no measurements yet.

Reopen if B9 or B12 shows that deleting expired jobs delays running ones, or that a rate query misses its target with the right index.

### Consequences

- Good: simpler constraints and migrations.
- Bad: deleting large jobs leaves dead rows for autovacuum to clean.

## Related

- [Database](../specification/database.md)
