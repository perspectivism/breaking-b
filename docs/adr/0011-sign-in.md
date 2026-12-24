# 0011: Entra sign-in for people, programs and MCP clients

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** IAM-01 to IAM-08, ADM-07, INF-01, MCP-01, MCP-03, K8S-01; B6, B8, B12, P1

## Context and problem statement

People, programs and agents all sign in with Microsoft Entra ID, without stored secrets. The Model Context Protocol (MCP) adds its own discovery rules. Facts below are from Microsoft Learn and the MCP specification, retrieved 2026-12-08; **no client has been tested yet.**

## Considered options

- **MCP client registration:** a client registered in advance; Client ID Metadata Documents; Dynamic Client Registration
- **Confirming a paid lookup:** Breaking B's own page, or the client's prompt
- **Listing role holders:** Microsoft Graph `Application.Read.All`, or no list

## Decision outcome

**Resource.** One Entra application with the four roles of IAM-02 and version 2 tokens, whose audience is the application's client ID. Scopes: `app.access` for the web app and the application programming interface (API), and `mcp.access` for MCP.

**An agent's token works only on MCP.** It carries the person's role, perhaps Admin, so the role alone is not enough:

| Where | A person's token needs | A program's token needs |
| --- | --- | --- |
| `/api`, all of it | `app.access`, an allowed client ID, and the role | The API client or Batch client role |
| `/mcp` | `mcp.access` and not `app.access`, and the role | The API client role |
| Confirming a lookup, and `/api` administration | Also the web app's own client ID | Refused |

The allowed client IDs are the web app's and any the operator adds for people's own REST programs; never the public MCP client's. A client could otherwise ask for `app.access` and the person might agree, so that scope also needs an administrator's consent, and only the web app is approved for it in advance. A program's token has no scope, so it is checked by role.

| MCP item | Value |
| --- | --- |
| Endpoint and application ID URI | `https://<host>/mcp`, no trailing slash |
| Metadata | `/.well-known/oauth-protected-resource/mcp`, and the same document at `/.well-known/oauth-protected-resource`; a `401` names the second, as [Microsoft documents](https://learn.microsoft.com/entra/agent-id/secure-mcp-server-with-entra-id). The [MCP specification](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization) has clients without that header try the first |
| Authorization server | `https://login.microsoftonline.com/<tenant>/v2.0`, which Microsoft uses for conventional clients; its `oauth21/2026-08` address selects the preview below. B8 tests this |
| Scope | `https://<host>/mcp/mcp.access` |

**A custom domain is needed for interactive MCP.** Entra accepts an `https` application ID URI only on [a domain verified in the tenant](https://learn.microsoft.com/entra/identity-platform/identifier-uri-restrictions). An Azure DNS (Domain Name System) label is not one the operator can verify. Without a custom domain, interactive MCP sign-in is documented as unavailable and everything else works. An unverified domain is supported the same way (maintainer, 2026-12-16): `deploy.sh` reads the tenant's verified domains (`GET /organization`, which `User.Read` allows) before creating anything; on one of them, or a subdomain, the application ID URI is `https://<host>/mcp`; otherwise it is `api://<tenant ID>/<app name>`, a form Entra accepts without a verified domain, the web and MCP scopes follow it, and the deploy warns that MCP clients cannot sign in interactively. Before this, Entra refused the `https` identifier halfway through the deployment, after the cluster was created. [0014](0014-aks-hosting.md) covers the same question for certificates.

**Interactive clients.** The deployment registers one public client with loopback redirects, for any client that accepts a client ID: `http://localhost` and `http://127.0.0.1`, each alone and with `/callback`, because Entra [ignores a loopback address's port but matches its path](https://learn.microsoft.com/entra/identity-platform/reply-url#localhost-exceptions) (retrieved 2026-12-18) and Claude Code uses `/callback`. Codex uses `http://127.0.0.1/callback/<ID>`, the ID being the first 12 characters of the SHA-256 of the server's address in base64url (observed in codex-cli 0.180.0, 2026-12-24), so `deploy.sh` works that address out and registers it too. Entra does not support Dynamic Client Registration, and its Client ID Metadata Documents are [a preview not recommended for production](https://learn.microsoft.com/entra/agent-id/client-id-metadata-documents), so neither is relied on. Microsoft also says to prefer registration in advance. A hosted client that needs its own redirect address is added by the operator.

**Automation.** The API client role with a federated credential or certificate, never a secret.

**Paid lookups.** A person confirms on Breaking B's own page. No client's elicitation prompt has been shown to need a person, so none is trusted.

**Clients to test:** Claude Code, Claude Desktop and Codex, in P1. Microsoft [lists Claude Code, Claude and Codex](https://learn.microsoft.com/entra/agent-id/client-id-metadata-documents#cimd-enabled-clients) as working with its preview; Claude Code and Codex accept a client ID registered in advance, tested against a stand-in with Entra's metadata and not yet against Entra ([what was tested](../mcp.md#connecting)). B8 tests the protocol against the MCP .NET library. `docs/mcp.md` records versions that worked, and nothing is listed as supported before that.

**B8 result.** The MCP C# SDK 2.4.1 client signs in end to end against the server (`McpSignInTests`): it follows the `401` challenge to the metadata, takes the authorization server at the `/v2.0` address, sends the client ID registered in advance with Proof Key for Code Exchange (PKCE) and the `mcp.access` scope, and lists the tools with the token. The authorization server in that test is a fake at Entra's address that advertises the `S256` PKCE method, which the client requires. Whether Entra's own metadata at either address satisfies the client is checked against a tenant in P1.

**Role list.** `Application.Read.All`, the least privileged permission that lists assignments, granted once by a tenant administrator and optional: without it the roles screen says so, and the no-Admin warning (IAM-06) cannot work.

### Consequences

- Good: one sign-in system, no secrets, and MCP callers get only their own role.
- Bad: interactive MCP needs a domain, and some clients need a setting for the client ID.
- Bad: `Application.Read.All` can read every application in the tenant; operators who mind can skip it.

### Group role assignments

Added at the B12 gate (2026-12-11), for IAM-05 and INF-01. The Microsoft Graph Bicep extension assigns roles to users only. Assigning a group to an application needs Microsoft Entra ID P1 or P2, and a failed assignment in the template would fail the whole deployment, while IAM-05 asks that the rest deploy and the failure be reported, without checking the tenant's license first. So `deploy.sh` gives each group its role after the deployment through Microsoft Graph (`appRoleAssignedTo`), skips a group that already holds it, and reports a failure with IAM-05's message; its summary lists any group still without its role.

## Related

- [API and MCP](../specification/api.md#mcp-tools)
- [Threat model](../security/threat-model.md)
