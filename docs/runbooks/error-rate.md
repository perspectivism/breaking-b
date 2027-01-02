# Error rate

**Alert** `ErrorRate`, critical: for 10 minutes, over 2 percent of requests to `api` have failed with server errors (Hypertext Transfer Protocol, HTTP, status 5xx). The cluster's own health probes are not counted.

## What it means

Users see failures. Common causes: the database is down or out of connections, a bad deployment, or a failing dependency such as Foundry, Microsoft Graph or storage.

## Check

[Reaching the cluster](README.md#reaching-the-cluster) covers access for the `kubectl` commands.

1. The **Application** dashboard: **Requests by route** shows which fail; then database connections and time.
2. The **Kubernetes** dashboard: restarts, and whether a rollout just happened.
3. `kubectl logs deployment/<api deployment> -n breaking-b`: exception types; logs never hold request contents.

## Fix

- Started with a deployment: roll it back ([deploy and roll back](deploy-and-rollback.md)).
- Database down: pricing fails closed while limits cannot be checked ([failures and recovery](../specification/operations.md#failures-and-recovery)); wait for Azure to recover it, or [restore](restore.md).
- One dependency failing: its routes fail alone; see [AI failing](ai-failing.md) for Foundry.

## Related

- [Latency](latency.md)
- [Runbooks](README.md)
