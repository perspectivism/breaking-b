# Crash loop

**Alert** `CrashLoop`, critical: a pod restarted over 3 times in 30 minutes.

## What it means

A container keeps exiting or failing its liveness probe. For `api`, other pods keep serving while one is available; for `worker`, jobs wait. An idle `worker` waits for jobs rather than exiting, so its restarts are failures too.

An image that cannot be pulled never starts, so it never restarts and does not raise this alert; [Copies missing](copies-missing.md) does, for `api`: the **Kubernetes** dashboard shows it under containers waiting (`ImagePullBackOff`), and the rollout stops ([deploy and roll back](deploy-and-rollback.md)). Check the image tag in the values and the cluster's access to the registry.

## Check

[Reaching the cluster](README.md#reaching-the-cluster) covers access for the `kubectl` commands.

1. The **Kubernetes** dashboard: restarts per pod, containers last stopped for lack of memory, and containers waiting by reason.
2. `kubectl describe pod <pod> -n breaking-b`: the last state and reason, such as `OOMKilled`.
3. `kubectl logs <pod> --previous -n breaking-b`: the output of the run that ended.

## Fix

| Reason | Do |
| --- | --- |
| `OOMKilled`, or `OutOfMemoryException` in the log | Raise the memory limit: [Out of memory](#out-of-memory) |
| Fails at start after a deployment | Roll back ([deploy and roll back](deploy-and-rollback.md)) |
| Database unreachable | Check Azure Database for PostgreSQL and the network policies |

### Out of memory

`api` and `worker` hold Medicare's data in memory: about 450 MiB for each set of releases, measured with 2026's data (2026-12-31), and more with each further year. A pod holds at most four: the set in use, a newer one being read, and two earlier ones someone asked for.

With your own Helm installation, raise the unit's `resources.limits.memory` in your values and upgrade.

On Azure, run `deploy.sh` with a larger `--app-memory`, in GiB (the default is 3). Later runs keep it. A change made on the cluster itself, such as `kubectl set resources`, is undone by Flux:

```bash
bash deploy.sh --resource-group rg-breaking-b --app-memory 4
```

`kubectl describe pod` shows the limit now. It covers `api` and `worker`; for another part, [report it](https://github.com/perspectivism/breaking-b/issues), so that a release can raise its limit. A limit above the memory of a node cannot be used in full: the node runs out first. `deploy.sh` takes at most 5 GiB for a small deployment, whose app nodes have 8, and 11 for the others, whose nodes have 16: Azure and the other pods need the rest.

## Related

- [Copies missing](copies-missing.md)
- [Runbooks](README.md)
