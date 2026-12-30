# 0032: Database sign-in for each unit

- **Status:** Accepted
- **Date:** 2026-12-11
- **Affected scope:** ARC-01, DB-06, DB-09, IAM-08, SEC-11, SEC-14, LOC-03, SCL-02; B12, P1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Verified facts](#verified-facts)
- [Related](#related)

## Context and problem statement

In Azure, PostgreSQL accepts only Microsoft Entra sign-in (SEC-11), and each unit has its own identity with only its group roles (DB-06, IAM-08). The local Compose stack has no Entra and must still keep separate credentials, read from files (LOC-03). Someone must create each unit's sign-in, and Kubernetes Event-driven Autoscaling (KEDA) needs to read queue counts without reading data (SCL-02).

## Considered options

- **Who creates sign-ins:** the `migrate` Job, as the server's only administrator; `deploy.sh` with the operator's own token; a person, by hand.
- **Local passwords:** sent to PostgreSQL as text; sent as a verifier computed by the client.

## Decision outcome

- **Three modes, one setting.** `Database:Authentication` is `Entra` (a workload identity token for each new connection, only with full certificate verification), `PasswordFile` (the Compose stack; the file is read for each new connection, and Production refuses it) or empty (tests).
- **`migrate` creates the sign-ins.** Its identity is the server's Entra administrator. After the migrations it creates each unit's principal from the object ID the deployment passes, refuses a name already bound to another object ID, and grants the unit's group roles. People who may read (DB-09) are added the same way, as users or groups, with only `people_reader`. Locally it creates password roles instead.
- **Local passwords never travel as text:** `migrate` sends a Salted Challenge Response Authentication Mechanism (SCRAM-SHA-256) verifier it computes, which equals the one PostgreSQL computes for the same password and salt (tested).
- **One place sets up connections.** `BreakingB.Database` builds every unit's data source from the setting, so the API host references it for that alone, as the worker host does ([dependency rules](../specification/architecture.md#dependency-rules)).
- **KEDA** signs in as its own identity with the new `queue_reader` role, which can read only the columns its counting queries use and, since [decision 0079](0079-search-by-meaning-prepares-itself.md), whether search by meaning is due. The chart's queries are the application's own text, which a test compares.

`deploy.sh` with the operator's token would make the cluster's sign-ins depend on who deployed last, and a person creating them by hand would be a step to forget.

### Consequences

- Good: no password in Azure, and each unit holds only its roles.
- Good: rebuilding the cluster recreates every sign-in with the same names.
- Bad: the Entra path cannot run locally (`pgaadauth` exists only in Azure); P1 checks it.

## Verified facts

From Microsoft Learn, retrieved 2026-12-11: [managing Entra roles in PostgreSQL flexible server](https://learn.microsoft.com/azure/postgresql/security/security-manage-entra-users) (`pgaadauth_create_principal_with_oid`, run on the `postgres` database, and `pgaadauth_list_principals`) and the token audience `https://ossrdbms-aad.database.windows.net/.default`; [KEDA's PostgreSQL scaler](https://keda.sh/docs/2.18/scalers/postgresql/) with `azure-workload` pod identity.

## Related

- [Database design](../specification/database.md)
- [0006: PostgreSQL](0006-postgresql.md)
