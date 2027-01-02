# Copies missing

**Alert** `CopiesMissing`, warning: for 15 minutes, fewer copies (pods) of `api` have been ready than the deployment wants.

## What it means

With at least one copy ready, people notice little: the others serve, with less room for load. With none, the web app does not open. Kubernetes does not count a pod that never became ready as restarting often, so [Crash loop](crash-loop.md) can stay quiet. Common causes: no node has room for the pod, the pod cannot reach the database or its files, or it does not load its prices in the time a start may take.

## Check

[Reaching the cluster](README.md#reaching-the-cluster) covers access for the `kubectl` commands.

1. The **Kubernetes** dashboard: replicas not available, containers waiting by reason, and memory against its limit.
2. `kubectl get pods -n breaking-b -l app.kubernetes.io/component=api`: **Pending**, or **Running** and not ready.
3. `kubectl describe pod <pod> -n breaking-b`: the events at the end name the cause.
4. `kubectl logs <pod> -n breaking-b`: for a pod that runs and is not ready.

## Fix

| Events or log say | Do |
| --- | --- |
| `Insufficient cpu` or `Insufficient memory` | The cluster may not add a node: on Azure, check the [vCPU quota](../deployment/azure.md#troubleshooting) and the largest number of nodes of the size |
| `ImagePullBackOff` | Check the image tag and the cluster's access to the registry ([deploy and roll back](deploy-and-rollback.md)) |
| The database is unreachable | Check Azure Database for PostgreSQL and the network policies |
| The startup probe failed after 10 minutes | The load is too slow: raise `api.startupSeconds` in the values |
| It started with a deployment | The earlier version keeps serving; [roll back](deploy-and-rollback.md) |

## Related

- [Crash loop](crash-loop.md)
- [Runbooks](README.md)
