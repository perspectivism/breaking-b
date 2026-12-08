# 0019: Zone redundancy

- **Status:** Proposed
- **Date:** 2026-12-08
- **Affected scope:** SCL-14; B12

## Context and problem statement

Spreading across availability zones survives the loss of one, at a cost. SCL-14 leaves the Standard and Large presets to the maintainer's availability and cost targets, which are [not set yet](../open-items.md#decisions). Small stays in one zone.

## Considered options

1. One zone for every preset
2. Nodes across zones, with the database in one
3. Nodes across zones, with a zone-redundant database standby

## Decision outcome

Not decided. **Proposed:** option 1 as the default and option 3 as a parameter for Standard and Large, so nobody pays for it unasked. Option 2 still fails with the database's zone. Due before B12, with an estimated cost.

### Consequences

- Good: the lowest cost by default.
- Bad: by default, losing a zone can stop the service until it recovers or is restored.

## Related

- [Costs](../specification/costs.md)
- [0014: Hosting on AKS](0014-aks-hosting.md)
