# 0018: Prometheus and Grafana in the cluster

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** OBS-01 to OBS-07, K8S-01, INF-01; B11, B12

## Context and problem statement

Operators need dashboards and alerts at low cost, the same locally and in Azure.

## Considered options

1. Prometheus and Grafana in the cluster
2. Azure Managed Prometheus and Grafana
3. Container Insights and Log Analytics

## Decision outcome

Option 1, as OBS-02 requires: the same dashboards run in Docker Compose, and no Azure service is billed for them. The application emits OpenTelemetry. Logs stay in the cluster's normal pod logs; Log Analytics is off.

Grafana signs in through Entra, with its own accounts off. **Since 2026-12-31** it has an Entra application, an address and one role, Viewer, of its own ([ADR 0087](0087-less-trust-on-azure.md)); the mapping of Breaking B's Admin role, below, was what came before. Its pod's workload identity replaces a client secret ([`client_authentication = workload_identity`](https://grafana.com/docs/grafana/latest/setup-grafana/configure-security/configure-authentication/azuread/), retrieved 2026-12-08). It maps the application's Admin role to its own and refuses anyone without a role it knows (`role_attribute_strict`), which includes Users; B11 checks the settings and P1 the behavior. Notices come from `api`, which reads Prometheus's current alerts, so nothing new accepts requests. Prometheus is not exposed. Telemetry holds no pricing inputs, protected health information or licensed codes.

### Consequences

- Good: no monitoring bill beyond the pods, and dashboards are files.
- Bad: if the cluster is down, so is its monitoring; Azure's own resource metrics remain.
- Bad: logs do not outlive their pods unless an operator turns on Log Analytics.

## Related

- [Operations](../specification/operations.md)
