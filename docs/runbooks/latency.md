# Latency

**Alert** `Latency`, warning: for 15 minutes, the 95th percentile of pricing one line in the web app, the REST API and MCP has been over 400 ms, twice its [target](../specification/non-functional-requirements.md#design-values).

Abbreviations: application programming interface (API), Model Context Protocol (MCP), Representational State Transfer (REST).

## What it means

The time measured is the pricing engine's own work for the request, from its inputs to its result; the request's authentication, rate limit and serialization are in the request latency panels of the **Application** dashboard. Pricing runs from memory; each request also takes its rate limit from the database. Slow pricing usually means busy processors, a slow database, or a change that made pricing slower.

## Check

1. The **Application** dashboard: pricing latency by channel, database operation time, requests per second.
2. The **Kubernetes** dashboard: processor use of the `api` pods and whether the autoscaler added pods.

## Fix

- Processors busy and at the autoscaler's maximum: raise it. On Azure, from `standard`, run `deploy.sh --size large` ([size presets](../specification/deployment.md#size-presets)). A `small` deployment cannot change size: deploy a second one with a new `--name` and hostname, then tear down the first ([why](../deployment/azure.md#run-it-again-or-change-settings)). With your own Helm installation, raise `api.autoscaling.maxReplicas`.
- Database slow: check Azure Database for PostgreSQL's processor, storage and connections.
- Started with a deployment: roll it back ([deploy and roll back](deploy-and-rollback.md)).

## Related

- [Error rate](error-rate.md)
- [Runbooks](README.md)
