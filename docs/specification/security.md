# Security and licensing architecture

How Breaking B protects data and respects licenses. Threats and their tests are in the [threat model](../security/threat-model.md).

Abbreviations: architecture decision record (ADR), application programming interface (API), artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT), electronic data interchange (EDI), GNU Affero General Public License (AGPL), Healthcare Common Procedure Coding System (HCPCS), Model Context Protocol (MCP), protected health information (PHI), Representational State Transfer (REST).

## Contents

- [Principles](#principles)
- [Who can do what](#who-can-do-what)
- [Where data may go](#where-data-may-go)
- [Uploaded claims](#uploaded-claims)
- [CPT content](#cpt-content)
- [Licensing](#licensing)
- [Not addressed](#not-addressed)
- [Entry points](#entry-points)
- [Related](#related)

## Principles

1. **Refuse by default.** Sign-in, roles, network paths, license permissions and AI requests all start closed.
2. **No process does everything.** The web-facing process cannot write price tables; the one that can takes no requests from the network.
3. **No stored secrets in Azure.** Identities replace passwords and keys. The one near-exception is a [webhook address](../adr/0017-notifications.md).
4. **Everything from outside is data**: files, pages, uploads and model output never give instructions.
5. **Keep little, briefly.** Pricing requests are not stored; uploads leave only listed fields.

## Who can do what

|  | User | Admin | API client | Batch client |
| --- | --- | --- | --- | --- |
| Search, price, explain, read the catalog | Yes | Yes | Yes | No |
| Load from the catalog | If allowed | Yes | If enabled for it | No |
| Paid web lookup | Approves each, or asks a question | Approves each, or asks a question | If enabled for it, lookups only | No |
| Batch jobs | Own | Own | No | Own |
| Settings, approvals, licenses | No | Yes | No | No |
| Others' jobs | No | Counts and redacted reasons | No | No |

Over MCP there are no batch jobs, settings, approvals or licenses for anyone. Grafana has an application and one role of its own, Viewer, which none of these roles gives ([ADR 0087](../adr/0087-less-trust-on-azure.md)). Sign-in: [ADR 0011](../adr/0011-sign-in.md). Pod and database permissions: [Identities](deployment.md#identities), [Roles](database.md#roles).

## Where data may go

| Data | Browser | Database | Logs | Foundry | Web search | MCP client |
| --- | --- | --- | --- | --- | --- | --- |
| Typed pricing inputs | Yes; draft in the tab | No | No | When asked about; search text for semantic search | Approved fields only | Its own request |
| Uploaded claims and results | Owner | Listed fields, until expiry | No | **Never** | **Never** | **Never** |
| HCPCS Level II and CMS data | Yes | Yes | Dataset names | Yes | Approved fields | Yes |
| CPT content | If licensed and enabled | If licensed | No | If also attested | If also attested | If also attested and enabled |
| Settings and audit | Admin | Yes | No values | No | No | No |

**Precedence.** Where rows meet, the strictest wins: an uploaded line with a CPT code follows the upload row everywhere, even with every attestation given.

## Uploaded claims

```mermaid
flowchart LR
  f[Uploaded file] -->|stream, memory only| p[Parser in api]
  p -->|listed fields| j[(job schema)]
  p -->|everything else| x[Discarded]
  j --> w[worker prices]
  w --> r[(Results)]
  r -->|owner only| o([Owner])
  j -->|Delete job or expiry| gone[Deleted]
  r -->|Delete job or expiry| gone
```

The list, and how related claims are linked without storing identities: [ADR 0009](../adr/0009-upload-privacy.md).

## CPT content

Off until an Admin accepts the license. Each use is its own permission, checked when used:

| Permission | Needs |
| --- | --- |
| CPT codes from CMS files, or your own AMA file | License accepted, with its attestation |
| Web, REST API, exports, archived files | The same, and the channel turned on |
| Foundry | The same, and the Foundry line of the AI attestation |
| MCP | The same, the MCP line, and the channel turned on |
| Web search | The same, the web search line, and web lookup on |

Revoking an attestation, a license end date the terms state, or new CMS license text withdraws it at once; a new copyright year alone does not ([ADR 0089](../adr/0089-license-copyright-year.md)). Files CMS lists are still subject to their own recorded terms (ING-20); a direct link is not permission. Removal deletes codes, descriptions, embeddings, findings, proposals, job data and archives that hold CPT.

## Licensing

| What | Rule | Enforced by |
| --- | --- | --- |
| Breaking B | AGPL-3.0-only, with dual licensing ([ADR 0004](../adr/0004-license.md)) | Package metadata, image labels |
| Contributions | Contributor agreement, accepted before merging | CLA Assistant, set up by the maintainer |
| Dependencies | The short list in LIC-08 | Continuous integration, from B1 |
| Running a modified version | A source link for its users | About page (LIC-07) |
| CMS public files | Recorded terms for each | Downloader refuses without them |
| CPT | Never in the repository, images or examples | Guards on every commit |
| X12 | No licensed source or library ([ADR 0010](../adr/0010-edi-parser.md)) | Cited field list, gate review |

CLA is the contributor license agreement.

## Not addressed

Compliance with the Health Insurance Portability and Accountability Act, which depends on the operator's agreements and procedures; malicious administrators; and customer-managed encryption keys.

## Entry points

The [threat model](../security/threat-model.md#entry-points) covers all 17.

## Related

- [Threat model](../security/threat-model.md)
- [Database](database.md#roles)
- [Artificial intelligence](ai.md#what-is-sent)
