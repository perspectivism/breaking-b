# 0086: Each coding edit pair is stored once, with the lists that have it

- **Status:** Accepted
- **Date:** 2026-12-31
- **Affected scope:** DB-03, DB-04, DB-05, ENG-08, EXP-03, ING-13, ING-19, CPT-06

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

The Centers for Medicare & Medicaid Services (CMS) publishes the whole table of procedure-to-procedure (PTP) edits every quarter, one for practitioners and one for outpatient hospitals, each in four files. Every release kept its own rows. In a database with the files for October 2026 and January 2027, that was 9,020,318 rows and 2,151 MB, two thirds of the database, and 99 percent of the January rows were October's again. Every start of Breaking B read both copies, and every quarter would add another.

## Considered options

1. **Keep one row for each release.**
2. **One row for each pair, with an array of the releases that list it.** A new quarter, or taking one out of use, rewrites nearly every row. Removing one quarter from the arrays rewrote 3,267,376 rows in 56 seconds and doubled the table.
3. **One row for each pair, with the first list that has it and the first later one that does not.**
4. **Option 3, with one row for practitioners and hospitals together.** 3,277,748 rows instead of 4,535,340. But they are two tables of CMS's, in files of their own: a hospital's edit would cite the practitioners' file.

## Decision outcome

Option 3.

- **Lists.** Each release is a list with a number in its series: one of CMS's four files of one of the two tables. A pair, with its dates, modifier indicator and rationale, is in every list from `listed_from` up to `listed_until`, or in all since when that is empty. The numbers follow the order of loading, not of the quarters, so quarters load in any order and a corrected quarter is one more list.
- **No duplicates.** A unique key over the series, the two codes, the terms and `listed_until` refuses a second copy of a pair, at setup as later. A pair that CMS ends and lists again later has two rows, with the gap between them.
- **Loading** a quarter compares its file with the last one loaded in the same place, then writes the pairs CMS added and marks those it ended.
- **Taking a quarter out of use** writes no pair: the bundle leaves the release out, as for any other data ([ADR 0008](0008-pricing-from-memory.md)).
- **Reading.** `ref.edit_ptp` is a view with the columns it had as a table. The checks between quarters and the list of what changed read it one release at a time, as before.
- **In memory** the quarters of a series share one table, read once, as of one moment, so a file published meanwhile is in the next read.
- **The row shown** is the pair's place in the first file loaded that lists it. When that is another quarter's file, the source says which.
- **Existing data** is converted once, by migration 0085. Nothing is downloaded again.

Measured in the development container on CMS's files for the two quarters, 2026-12-31:

|  | Before | After |
| --- | --- | --- |
| Rows | 9,020,318 | 4,535,340 |
| Table and indexes | 2,151 MB | 475 MB |
| Reading all prices into memory at a start | 13.8 to 14.2 s | 9.8 to 10.0 s |
| Memory held by them | 532 MiB | 494 MiB |
| Rows written for a next quarter's file of 675,041 pairs with 1 percent changed (synthetic) | 675,041 | 13,510 |

The conversion took 55 seconds. One of its statements takes longer than the 30 seconds a query gets unless told otherwise, so migrations have no such limit now. It wrote about 1.7 GB of temporary files and 400 MB of write-ahead log; the database grew from 3.0 to 3.5 GB while it ran, then shrank to 1.3 GB. Time and space grow with the quarters loaded. A checksum of each release's rows, without their row numbers, was the same before and after for all 16.

### Consequences

- Good: another quarter adds only what CMS changed, on disk and in memory.
- Good: a start is faster, and stays so as quarters are added.
- Bad: a pair's row number in later quarters' files is no longer known.
- Bad: withdrawing a license deletes a pair from every quarter at once. Loading the files again gives it back.
- Bad: the version before this one reads the view, but cannot load coding edits into it or delete from it. If the application is rolled back to that version, coding edits wait until it is upgraded again, and so does deleting anything a withdrawn license covered, since that version deletes from every table at once or not at all. The withdrawn content is hidden at once all the same. This departs from [ADR 0007](0007-migrations.md), under which it would keep working in full.

## Related

- [ADR 0036: Coding edits in memory](0036-coding-edits.md)
- [Coding edits](../payment-systems/coding-edits.md)
- [Database](../architecture/database.md)
