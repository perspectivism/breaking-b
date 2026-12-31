# 0008: Pricing from memory, with shared rate limits in PostgreSQL

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** ENG-08, SCL-05, SCL-11, API-03, BULK-03, CPT-10; B4, B6, B12, C3

## Context and problem statement

ENG-08 prices from immutable in-memory snapshots with no query per request. Four other requirements need shared state: limits that hold across pods (SCL-11), permission to serve Current Procedural Terminology (CPT) content that fails closed (CPT-10), pricing with past releases (ING-19), and a rate the user chose from a web lookup (ENG-13).

## Considered options

- **Rate limits:** counters in PostgreSQL; a counter per pod (wrong in aggregate); Redis (a new service, ARC-03); the gateway ([none available](../specification/phase-a-questions.md#platform))
- **CPT permission:** checked in the database on use, or cached with a delay
- **When the database is down:** refuse, or price without limits

## Decision outcome

Prices are never read from the database for the active bundle. Five reads are allowed:

| Read | When | Why not memory |
| --- | --- | --- |
| Rate-limit counter | Every request, before pricing | Must be one count for all pods |
| CPT permission | A request or job step that uses Level I content | Withdrawal must take effect at once |
| An older snapshot | A cutoff or replay whose releases are not loaded | Loaded once, then reused; at most two are held, those being read included (four until 2026-12-31: each takes about 450 MiB with 2026's data, and a pod holds them beside the set in use and a newer one). The least recently used makes room before a read starts, so a read that fails costs that one, and requests that keep asking for three older bundles read them again each time. Cutoff days that resolve to the same releases share one read, and those of the newest bundle use it. At most two are read at once, and a third is refused with `503` before it takes a place, never queued. An unknown bundle or a day after today is refused before it takes a place, and a request waiting on another's read holds no database connection |
| One ZIP code | A location asked for before the first bundle is in memory (2026-12-31) | It needs one row and nothing else, and someone is waiting for it. Prices still wait for the whole bundle |
| A web finding | A request that uses its rate | Checks that it exists, has not expired and may be used by this person |

- **Limits** use one atomic insert-or-update per request, keyed by identity, kind of limit and time window, in an unlogged table; old windows are deleted. Losing it in a crash only resets a window.
- **The database being down means `503`.** Pricing without limits would be an unprotected path.

B12 measures the counter's load. If it misses the latency target, pods may reserve small blocks of requests, within the 10 percent tolerance.

### Consequences

- Good: pricing is bound by processor time and scales by adding pods.
- Good: no new service; a withdrawn license stops being served immediately.
- Bad: one small write per request, and pricing stops with the database.
- Bad: a fixed window lets a caller spend two windows' allowance around a boundary.

## Related

- [Architecture](../specification/architecture.md#a-pricing-request)
- [Design values](../specification/non-functional-requirements.md#design-values)
