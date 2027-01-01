# 0087: Grafana, DNS records and requests without a sign-in on Azure

- **Status:** Accepted
- **Date:** 2026-12-31
- **Affected scope:** OBS-04, SEC-04, SEC-07, SEC-11, INF-02, DEP-02, DEP-06, TDN-02, K8S-01, API-02; changes [ADR 0018](0018-observability.md) and [ADR 0031](0031-gateway-certificate.md)

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Verified facts](#verified-facts)
- [Related](#related)

## Context and problem statement

A security review before the first Azure deployment found more trust than the design needs:

- **Grafana** signed people in through Breaking B's own Entra application and was served at `/grafana`, on the app's own address. Every Breaking B Admin was a Grafana Admin, who can change data sources and query everything Prometheus holds. Someone who only watches the system had to be a Breaking B Admin. No flaw in Grafana was found. But a browser treats pages at one address as one site, so if Grafana ever had one, an attacker could have used it to reach the app's sign-in tokens.
- **The gateway's identity** could change every record in the operator's Azure Domain Name System (DNS) zone, which may serve other systems, to keep one address record.
- **Anyone** could read the application programming interface (API) description and the readiness check, and could send requests without a sign-in at any rate.

## Considered options

For Grafana:

1. Keep it as it was.
2. **An address, an Entra application and a role of its own.**
3. Keep the address and give it only its own application. The shared origin stays.

For the DNS records:

1. Keep the role, on a child zone made for Breaking B alone. The operator must create and delegate one.
2. **`deploy.sh` writes the records with the access of the person deploying.**

## Decision outcome

- **Grafana on Azure** has its own host name, by default the app's with `-grafana` after its first part, so a wildcard certificate covers both; where that name could be in someone else's domain, it goes under the app's. Its Entra application has one role, Viewer, and requires assignment. `deploy.sh` gives the role to the person deploying and to nobody else: Breaking B's Admins are added there one by one or as a group. Nobody signs in as a Grafana Admin or Editor; dashboards and data sources are files in the chart. Snapshots and public dashboards are off. `--grafana-hostname none` leaves Grafana out.
- **Elsewhere** nothing changes: Docker Compose and the `kind` test serve it at `/grafana/` without a sign-in, on the computer that runs them.
- **DNS.** Nothing in Azure or the cluster has access to the zone. `deploy.sh --dns-zone` writes one address record for each of the two names, marked with the deployment ID, and leaves alone a record that is not its own. `teardown.sh` takes the gateway's address out of every marked record, also in a zone given up since, which the deployment's settings keep. The gateway's address does not change while the deployment exists.
- **The gateway's listener** names no host, so one listener and one certificate serve both names. Each route names its own.
- **The API description** needs the sign-in the API needs. On an instance without sign-in it is open, as the API is. The **Status** page downloads it.
- **Health checks** answer the cluster only: through the public address they are `404`.
- **Requests without a valid sign-in** are limited to 1,200 a minute from one internet address, an IPv6 one counted by its first 64 bits. Each `api` pod counts in memory, so a flood never reaches the database. The gateway keeps the caller's address (`externalTrafficPolicy: Local`). Private addresses are not counted, since one can stand for a whole network.

### Consequences

- Good: a person can watch the system without any right in Breaking B, and the reverse.
- Good: taking over the gateway's identity gives the certificate and nothing in DNS.
- Bad: the certificate must cover two names, and without `--dns-zone` the operator adds two records.
- Bad: an address changed outside `deploy.sh` is not followed until it runs again.
- Bad: with `externalTrafficPolicy: Local`, a node without a gateway pod takes no traffic. Azure's load balancer checks this on each node.
- Bad: the address limit is for each pod, so the total grows with the pods, and it does not stop a flood from many addresses. Azure's basic network protection covers the network layer.

## Verified facts

From Microsoft Learn, retrieved 2026-12-31: [customizing the gateway's resources](https://learn.microsoft.com/azure/aks/app-routing-gateway-api#resource-customizations) and [its ConfigMap](https://learn.microsoft.com/azure/aks/istio-gateway-api#configmap-customizations) (which fields may be set, `externalTrafficPolicy` among them); [DNS and certificates with it](https://learn.microsoft.com/azure/aks/app-routing-gateway-api-dns-tls) (the certificate options are the listener's, and no host name is required). Not yet tried on Azure: a listener without a host name together with those options, and that the caller's address reaches the application ([open items](../open-items.md)).

## Related

- [0018: Prometheus and Grafana in the cluster](0018-observability.md)
- [0031: The gateway's certificate](0031-gateway-certificate.md)
- [Threat model](../security/threat-model.md)
