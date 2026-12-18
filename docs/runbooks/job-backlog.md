# Job backlog

**Alert** `JobBacklog`, warning: the oldest queued bulk job has waited over 15 minutes.

## What it means

Workers are not taking jobs. Kubernetes Event-driven Autoscaling (KEDA) starts `worker` pods when jobs are queued, from zero.

## Check

[Reaching the cluster](README.md#reaching-the-cluster) covers access for the `kubectl` commands.

1. The **Application** dashboard: jobs by state and the oldest waiting job.
2. `kubectl get hpa,events -n breaking-b`: whether KEDA reads the database and wants pods. With Cluster Admin, `kubectl describe scaledobject <worker> -n breaking-b` says more.
3. `kubectl get pods -n breaking-b`: `worker` pods pending (no capacity), crashing (see [Crash loop](crash-loop.md)) or running.

## Fix

- No pods requested: fix KEDA's database connection as those events report it.
- Pods pending: add node capacity, or lower the worker's requests.
- Pods running but jobs not moving: check their output, `kubectl logs <worker pod> -n breaking-b`. A job whose lease expires is retried; after 3 attempts it fails and its owner can resubmit.

## Related

- [Bulk pricing and electronic data interchange (EDI)](../bulk-and-edi.md)
- [Runbooks](README.md)
