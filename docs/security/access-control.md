# Access control

Who can sign in to Breaking B, what each role may do, and how administration is kept to Admins in the web app.

## Contents

- [Sign-in](#sign-in)
- [Roles](#roles)
- [Tokens by channel](#tokens-by-channel)
- [Administration](#administration)
- [First-run setup](#first-run-setup)
- [Current Procedural Terminology content](#current-procedural-terminology-content)
- [Audit log](#audit-log)
- [Related](#related)

## Sign-in

A deployment signs people and programs in with Microsoft Entra ID (IAM-01): the web app through the Microsoft Authentication Library (MSAL), and the application programming interface (API) and Model Context Protocol (MCP) server by checking each token's signature, issuer, audience and lifetime. A person signs in and out on Microsoft's page; the web app keeps tokens for the browser tab's session only, and signing out in one tab clears them in the others. A new tab asks Microsoft without showing anything (`prompt=none`) and signs in as the one person Microsoft knows in that browser. The page with **Sign in** stays after a sign-out, and when Microsoft needs a password, a second factor or a choice between accounts; it is tried once, not on every reload. The API writes the authority, client ID and scope into the page it serves, and the page's Content Security Policy lets it connect to and frame only that authority. Programs use their own identity with a federated credential or certificate, never a secret: a program's token that Entra marks as obtained with a client secret (`azpacr` or `appidacr` of `1`) is refused. Settings: [Development](../development.md#development-sign-in).

Development sign-in, for Docker Compose and the dev container, signs every request in as one user, and [refuses requests from other web pages](../development.md#development-sign-in). The API refuses to start in Production with it (IAM-07).

## Roles

Roles are app roles in Entra (IAM-02), assigned in the Entra admin center; Breaking B only reads them.

| Role | Value in the token | Holds it | May |
| --- | --- | --- | --- |
| User | `User` | A person | Search, price, explain, read the catalog; load from it if allowed |
| Admin | `Admin` | A person | The same, and administration in the web app |
| API client | `ApiClient` | A program | Search, price, explain, read the catalog; load if an Admin allows it |
| Batch client | `BatchClient` | A program | [Batch jobs](../bulk-and-edi.md), its own only; no search or pricing |

The app registration defines these four values; the deployment creates them with it. Access is denied by default (IAM-03): the deployment turns on **Assignment required** on the enterprise application, so Entra issues no token to anyone without a role, and the API refuses a token that carries none of these roles.

The full matrix, with batch jobs and paid lookups: [Security architecture](../specification/security.md#who-can-do-what). The Roles screen lists who holds each role, read from Microsoft Graph with the pod's workload identity and kept for 5 minutes (ADM-07). When no one holds the Admin role, every signed-in person sees a warning (IAM-06).

## Tokens by channel

A role alone is not enough: an agent's token may carry an Admin's role, so each channel also checks the token's scope and client (architecture decision record [ADR 0011](../adr/0011-sign-in.md)).

| Channel | A person's token needs | A program's token needs |
| --- | --- | --- |
| Representational State Transfer (REST) API, `/api` | `app.access`, the web app's client ID or one in `Authentication:Entra:RestClientIds`, and the role | The API client or Batch client role |
| MCP, `/mcp` | `mcp.access` and not `app.access`, and the role | The API client role |
| Administration, `/api/v1/admin` | `app.access`, the web app's own client ID, and the Admin role | Refused |

## Administration

The web app's administration screens are Status, Releases, Sources, Licenses, Current Procedural Terminology (CPT) content, Documents, Settings, Webhooks, Roles and Audit log. The web app shows them only to Admins; the API refuses every administration path to any other role or client. Each change is checked by the server, and a refused change returns why and changes nothing. Endpoints: [REST API](../api.md#administration).

## First-run setup

Until an Admin finishes first-run setup (ADM-10), every path under `/api/v1` but the account and administration, and every MCP call, answers `503`. The build details at `/api/about` and the API description at `/openapi` still answer anyone signed in. People who are not Admins see a waiting page. Setup: [First-run setup](../deployment/first-run.md).

## Current Procedural Terminology content

Current Procedural Terminology (CPT) codes and descriptions are served only on the channels an Admin turns on, under a license the Admin accepted, and checked on every use (CPT-10). A Level I code or modifier on any other channel is refused with a field error, and search leaves such codes out. Withdrawal takes effect within 10 seconds on every server ([ADR 0026](../adr/0026-administration.md)). Modes, statements and removal: [Data licensing](../data-licensing.md#cpt-content).

## Audit log

Every administration change is recorded with the Admin's Entra object ID, the time, and the old and new values (ADM-08). The API's database role can add entries but never change or delete them. Webhook addresses are recorded by their host only.

## Related

- [ADR 0011: sign-in](../adr/0011-sign-in.md)
- [ADR 0026: administration](../adr/0026-administration.md)
- [REST API](../api.md)
- [Security architecture](../specification/security.md)
- [Threat model](threat-model.md)
