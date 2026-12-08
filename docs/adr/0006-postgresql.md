# 0006: PostgreSQL as the only data service

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** DB-01 to DB-10, BULK-04, ARC-03, SCL-04, SCL-12; B2, B9, B12

## Context and problem statement

Breaking B needs relational data with date ranges, text and vector search, a job queue and shared counters. Every extra service adds cost and something to secure.

## Considered options

1. PostgreSQL for all of it
2. PostgreSQL plus Redis (counters), Service Bus (jobs) and a search service
3. An object-relational mapper instead of hand-written Structured Query Language (SQL)

## Decision outcome

Option 1, with Dapper over Npgsql and hand-written, parameterized SQL in one place per module (DB-10). `Pgvector.Dapper` exists for vectors (0.3.1, MIT); B10 tests it.

- **Versions** are pinned in B1. Dapper 2.1.100 and Npgsql 11.0.0 both target .NET 10.
- **Queue:** rows with leases, taken by workers; no queue abstraction.
- **No PgBouncer.** The [connection budget](../specification/database.md#connections) is far below the server's limit. The built-in pooler supports Entra sign-in but [not the Burstable tier](https://learn.microsoft.com/azure/postgresql/connectivity/concepts-pgbouncer#limitations) the Small preset uses (retrieved 2026-12-08). Its default transaction pooling would also break session features such as the [migration lock](0007-migrations.md) and publication notices.

### Consequences

- Good: one service to back up, secure and pay for; jobs and their results commit together.
- Good: query-plan tests run the SQL that ships.
- Bad: everything that needs the database fails with it, and bulk throughput is bounded by its writes (SCL-08).

## Related

- [Database](../specification/database.md)
- [0020: No table partitioning yet](0020-partitioning.md)
