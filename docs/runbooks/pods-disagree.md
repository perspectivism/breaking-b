# Pods disagree

**Alert** `PodsDisagree`, critical: for 15 minutes, `api` pods have priced with different bundles. It needs two pods: an instance with one never raises it.

Abbreviations: architecture decision record (ADR).

## What it means

Each pod loads the newest published bundle into memory. One that cannot, for lack of memory or because the database is unreachable from it, keeps the older bundle, so the same request can get different amounts depending on the pod. Each estimate names its bundle.

## Check

[Reaching the cluster](README.md#reaching-the-cluster) covers access for the `kubectl` commands.

1. The **Data integrity** dashboard: **Copies with older data**, and the data version of each copy, by pod.
2. The **Kubernetes** dashboard: memory of the lagging pod against the limit.
3. `kubectl logs <pod> -n breaking-b` for the lagging pod.

## Fix

Delete the lagging pod: `kubectl delete pod <pod> -n breaking-b`. Its replacement loads the newest bundle before it takes traffic. If replacements also fall behind, the snapshot has outgrown the `api` memory limit: [raise it](crash-loop.md#out-of-memory).

## Related

- [ADR 0008: pricing from memory](../adr/0008-pricing-from-memory.md)
- [Runbooks](README.md)
