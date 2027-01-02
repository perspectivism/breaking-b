# API and MCP contracts

The Representational State Transfer (REST) application programming interface (API) and the Model Context Protocol (MCP) tools, with representative examples. From B6 the generated references are authoritative and every example runs in continuous integration.

Abbreviations: artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), Healthcare Common Procedure Coding System (HCPCS), JavaScript Object Notation (JSON), Request for Comments (RFC).

## Contents

- [Conventions](#conventions)
- [Endpoints](#endpoints)
- [Pricing example](#pricing-example)
- [Unpriced example](#unpriced-example)
- [Other examples](#other-examples)
- [Errors and limits](#errors-and-limits)
- [Batch jobs](#batch-jobs)
- [MCP tools](#mcp-tools)
- [Names](#names)
- [Entry points](#entry-points)
- [Related](#related)

## Conventions

- Base path `/api/v1`, except `/api/about` and its two text files. Sign-in with an Entra token; roles in the tables.
- **Amounts in the examples are placeholders** such as `"<amount>"`: no price is shown until a test produces it. Codes are HCPCS Level II.
- Amounts are decimal strings, so no client rounds them. An unavailable amount is `null`, with a reason.
- Codes, modifiers and ZIP codes are strings. Dates are `YYYY-MM-DD`. A date range's `from` and `to` are its first and last days.
- Clients ignore fields they do not know, and treat an unknown status or reason as needing review.
- Responses with pricing, jobs or results are sent `Cache-Control: no-store`.

## Endpoints

| Method and path | Does | Role |
| --- | --- | --- |
| `POST /codes/search` | Search codes | User, API client |
| `POST /codes/explain` | Plain-language explanation | User |
| `POST /hospitals/search` | Find a hospital by name (R3) | User, API client |
| `POST /locations/resolve`, `GET /locations/counties?state=` | Resolve a ZIP code, with nearby ones if it is missing; list counties | User, API client |
| `POST /modifiers/search` | Search modifiers | User, API client |
| `POST /required-inputs` | Inputs the lines need, alone and together, with reasons | User, API client |
| `POST /price` | Price one line or an encounter; compare dates; supply a rate; set a cutoff | User, API client |
| `POST /policy-evaluation` | Run checks and rules without totals | User, API client |
| `POST /explanations` | The trace for a priced request | User, API client |
| `POST /lookups` | Approved web lookup, one or bulk | User; API client if enabled |
| `GET`, `POST /lookup-approvals/{id}` | Show and confirm a lookup an agent asked for | User, only with [the web app's own token](../adr/0011-sign-in.md) |
| `POST /questions` | Ask about a price | User |
| `GET /glossary` | Terms | User, API client |
| `GET /datasets` | Versions, freshness, available pricing dates | User, API client |
| `GET /catalog` | Every release and its status | User, API client |
| `POST /catalog/loads`, `GET /catalog/loads/{id}` | Request and follow a load | User; API client if enabled |
| `GET /sources/{id}`, `GET /sources/{id}/file` | Provenance; archived copy where permitted | User, API client |
| `GET /rule-coverage` | What this release can evaluate | User, API client |
| `GET /cpt-status` | Whether licensed content is enabled | User, API client |
| `GET /mcp-connection` | Where an AI assistant connects, and how it signs in (MCP-06) | User, API client |
| `GET /account` | Who is signed in, with their roles ([ADR 0023](../adr/0023-worksheet-state.md)) | User, API client |
| `POST /jobs`, `GET`, `PATCH`, `DELETE /jobs/{id}` | Create, follow, review or delete a batch job | User, Batch client |
| `POST /jobs/{id}/queue` | **Price all** | User, Batch client |
| `GET /jobs/{id}/results` | Summary, pages or a stream | User, Batch client |
| `POST /jobs/{id}/remittances` | Attach an 835 (R4) | User, Batch client |
| `GET`, `PUT`, `DELETE /jobs/{id}/reconciliation`; `GET /jobs/{id}/reconciliation/lines` and its downloads | Follow, compare as of a publication cutoff, delete, and read a payment reconciliation (R4) | User, Batch client |
| `/admin/...` | Settings, releases, mappings, attestations, audit | Admin |
| `GET /api/about` | Version and source link | Any signed-in |
| `GET /api/about/license`, `GET /api/about/notice` | The license and `NOTICE` as plain text (LIC-07) | Any signed-in |

`/cpt-status` reports Current Procedural Terminology (CPT) content status.

B6 serves search, required inputs, pricing, policy evaluation, explanations, the glossary, datasets, the catalog and loads, sources, rule coverage, CPT status and `/api/about`. B7 adds `GET /account`, `GET /api/about/license` and `/api/about/notice`, `POST /locations/resolve`, field positions and the archived copy on sources, historical comparison (`compareDates`, `dateRange`) and every description of a code with its source (DESC-05). `GET /locations/counties` and nearby ZIP codes wait for C1, where physician fee schedule localities first need a county, and for a confirmed ZIP area source ([Phase A questions](phase-a-questions.md)); until then `nearby` is empty. The others arrive with their milestones: administration and Entra sign-in in B8, jobs in B9, lookups, questions and explanations in plain language in B10, hospitals in E2.

Searches and lookups by value are `POST`, with the value in the body, so no code, ZIP code or date from an upload can reach a URL or a gateway log (API-03). URLs hold only opaque IDs and public names such as a dataset or state.

## Pricing example

`POST /api/v1/price`

```json
{
  "settings": { "deductible": { "2026": { "status": "unknown" } } },
  "lines": [
    {
      "id": "1",
      "code": "E0143",
      "modifiers": ["NU"],
      "dateOfService": "2026-11-03",
      "units": 1,
      "location": { "zip": "<zip>" },
      "charge": "<amount>"
    }
  ]
}
```

`200 OK`, abridged:

```json
{
  "bundleId": "00000000-0000-0000-0000-000000000000",
  "engineVersion": "<version>",
  "availablePricingDates": [
    { "line": "1", "ranges": [{ "from": "<date>", "to": "<date>" }] }
  ],
  "note": "Original Medicare Part B estimate, not a payment decision. Medicare decides coverage and medical necessity from the claim and the patient's record.",
  "lines": [
    {
      "id": "1",
      "estimates": [
        {
          "paymentSystem": "dmepos",
          "amounts": {
            "feeSchedule": { "status": "available", "value": "<amount>" },
            "allowed": { "status": "available", "value": "<amount>" },
            "medicarePayment": {
              "status": "scenarios",
              "scenarios": [
                { "deductible": "met", "value": "<amount>" },
                { "deductible": "notMet", "value": "<amount>" }
              ]
            },
            "patientResponsibility": {
              "status": "scenarios",
              "scenarios": [
                { "deductible": "met", "value": "<amount>" },
                { "deductible": "notMet", "value": "<amount>" }
              ]
            }
          },
          "facts": {
            "dateBasis": {
              "kind": "requestedDate",
              "date": "2026-11-03",
              "reason": "requested_date",
              "text": "Calculated for the requested date."
            },
            "geographicBasis": "local",
            "defaults": [],
            "chargeReview": {
              "status": "chargeBelowFeeSchedule",
              "reason": {
                "reason": "charge_below",
                "text": "<from the catalog>"
              },
              "charge": "<amount>",
              "feeSchedule": "<amount>",
              "allowed": "<amount>",
              "difference": "<signed amount>"
            },
            "rateSource": {
              "kind": "cmsDataset",
              "dataset": "dmepos",
              "release": "DME26-D"
            }
          },
          "attention": [
            {
              "reason": "not_implemented_in_release",
              "affects": ["allowed"],
              "text": "<from the reason-code catalog>",
              "nextSteps": []
            }
          ],
          "references": [],
          "trace": [
            {
              "step": "1",
              "rule": "<rule id>",
              "formula": "<formula with values>",
              "result": "<amount>",
              "sources": [
                {
                  "sourceId": "<id>",
                  "file": "DMEPOS_OCT",
                  "row": 0,
                  "field": "<field name>"
                }
              ]
            }
          ],
          "checks": [
            {
              "check": "mue",
              "status": "skipped",
              "reasons": ["not_implemented_in_release"]
            }
          ]
        }
      ]
    }
  ],
  "totals": [
    {
      "paymentSystem": "dmepos",
      "amount": "allowed",
      "status": "complete",
      "value": "<amount>",
      "linesIncluded": 1,
      "linesTotal": 1,
      "excluded": []
    }
  ]
}
```

`trace` is returned when the request sets `"include": ["trace"]`; otherwise `POST /explanations` with the same body and the `bundleId` gives it. Nothing is stored between the two.

Optional request members:

| Member | Effect |
| --- | --- |
| `compareDates`, `dateRange` | Historical comparison (EXP-07) |
| `publishedAsOf` | Price as published on a day no later than today anywhere on Earth, the date at Coordinated Universal Time (UTC) plus 14 hours (ING-19) |
| `referenceDates` | Accept the earlier rates offered for each set, by their date (ENG-12) |
| `suppliedRate` on a line | Amount, what it represents, and source `user`, or `web_lookup` with a finding ID and no amount (ENG-13) |
| `session` on a line | A label; lines sharing one were in the same session. Required where a [session rule](pricing-engine.md#scope-of-cross-line-rules) applies |
| `bundleId` | Replay an earlier result exactly |
| `externalFindings[]` (response) | Web findings, apart from amounts (AI-04) |

**Upload marks (WS-05, BULK-08).** Because results are not stored, the request itself says what came from an uploaded file; rows pasted or imported into the worksheet count as typed ([ADR 0091](../adr/0091-pasted-rows-count-as-typed.md)). A line or `settings` may carry `"uploadMarked": ["code", "units"]`, naming its marked fields. The web app always sends it. Then:

- `POST /lookups` refuses a marked line.
- `POST /questions` refuses a pricing body with any mark. For those screens the web app sends only a predefined question, `{"questionId": "<id>"}`, with no pricing body.
- Jobs are marked by the server, whatever the request says.

## Unpriced example

A single request that cannot be priced returns RFC 9457 problem details, `422` with content type `application/problem+json`:

```json
{
  "type": "/problems/estimate-unavailable",
  "title": "Estimate unavailable",
  "status": 422,
  "detail": "<from the reason-code catalog>",
  "reason": "no_data_for_date",
  "dateOfService": "2024-05-01",
  "availablePricingDates": [{ "from": "<date>", "to": "<date>" }],
  "amounts": { "allowed": null },
  "nextSteps": [
    {
      "action": "load",
      "fills": ["rate"],
      "request": {
        "method": "POST",
        "path": "/api/v1/catalog/loads",
        "body": { "releaseIds": ["<id>"] }
      }
    },
    {
      "action": "referenceDate",
      "fills": ["rate"],
      "parameter": "referenceDates",
      "value": "<date>"
    },
    { "action": "otherDate", "fills": ["rate"], "parameter": "dateOfService" },
    {
      "action": "suppliedRate",
      "fills": ["rate"],
      "parameter": "suppliedRate",
      "value": "<payment system>"
    }
  ]
}
```

A supplied rate that was not used is listed in `refusedRates` with its reason, as on a priced response. Next steps are in priority order, official data first; a step appears only if this caller can take it. `data` says what loading the missing release would take, when the caller cannot start it. A request is unavailable when no amount at all is known; an accepted reference date that can no longer be used is reported as its reason. In a multi-line request the same members sit on the line, and the response is `200`.

## Other examples

| Request | Response, abridged |
| --- | --- |
| `POST /codes/search` `{"q":"folding walker","date":"2026-11-03"}` | `{"items":[{"code":"E0143","description":"<long>","shortDescription":"<short>","matched":"words"}],"next":null}` |
| `POST /modifiers/search` `{"q":"rental","date":"2026-11-03"}` | `{"items":[{"code":"RR","description":"<text>","shortDescription":"<text>","matched":"words"}],"next":null}` |
| `POST /required-inputs` `{"lines":[{"id":"1","code":"A0428","dateOfService":"2026-11-03"}]}` | `{"lines":[{"line":"1","paymentSystems":["ambulance"],"required":[{"input":"zip","reason":"<why>","choices":[]}],"optional":[{"input":"charge","reason":"<why>","choices":[]}],"unavailable":null,"availablePricingDates":[]}]}` |
| `POST /policy-evaluation` (a pricing body) | `{"bundleId":"<id>","lines":[{"line":"1","estimates":[{"paymentSystem":"dmepos","checks":[{"check":"<rule>","status":"skipped","reasons":[{"reason":"not_implemented_in_release","text":"<text>"}],"affects":["allowed"]}]}]}]}` |
| `POST /lookups` `{"approved":true,"items":[{"line":"1","fields":["description"],"code":"E0143"}]}` | `{"outcomes":[{"line":"1","field":"description","status":"noMatch"}],"externalFindings":[]}` |
| `POST /questions` `{"request":{},"bundleId":"<id>","question":"Why this payment system?"}` | `{"answer":[{"text":"<sentence>","kind":"fact","citations":["<id>"]}]}` |
| `GET /glossary?term=GPCI` | `{"items":[{"term":"GPCI","fullName":"Geographic Practice Cost Index","definition":"<sentence>","sourceId":"<id>"}]}` |
| `GET /datasets` | `{"bundleId":"<id>","items":[{"dataset":"dmepos","title":"<title>","checkedAt":"<time>","heldSince":null,"releases":[{"releaseId":"<id>","name":"DME26-D","pricingDates":[{"from":"<date>","to":"<date>"}]}]}]}` |
| `GET /catalog?dataset=dmepos&year=2026` | `{"items":[{"releaseId":"<id>","dataset":"dmepos","name":"DME26-D","year":2026,"status":"readyToPrice"}]}` |
| `POST /catalog/loads` `{"releaseIds":["<id>"]}` | `202`, `Location`, `Retry-After`; `{"id":"<id>","status":"loading","releases":[{"releaseId":"<id>","status":"loading","reason":null}]}` |
| `POST /catalog/loads` `{"year":2025}` | As above, for every release of 2025 still to load and those each needs |
| `GET /catalog/loads/{id}` | `{"id":"<id>","status":"partial","releases":[{"releaseId":"<id>","status":"refused","reason":"needsAdminReview"}]}` |
| `POST /locations/resolve` `{"zip":"<zip>","date":"2026-11-03"}` | `{"status":"notFound","zip":"<zip>","state":null,"reason":{"reason":"zip_unknown","text":"<from the catalog>"},"nearby":[]}`; `nearby` lists ZIP codes with their localities once a ZIP area source is loaded |
| `POST /hospitals/search` `{"q":"<name>","date":"<date>"}` | `{"items":[{"ccn":"<number>","name":"<name>"}],"next":null}` (the CMS Certification Number) |
| `POST /codes/explain` `{"code":"E0143"}` | `{"label":"AI explanation","text":"<sentence>","original":"<description>"}` |
| `POST /questions` `{"questionId":"how-fee-schedules-work"}` | `{"answer":[{"text":"<sentence>","kind":"fact","citations":["<id>"]}]}` |
| `GET /jobs/{id}` | `{"state":"running","read":100,"priced":40,"flagged":2,"expiresAt":"<time>"}` |
| `PATCH /jobs/{id}` `{"edits":[{"line":17,"field":"modifiers","value":["NU"]}]}` | `{"state":"review","flagged":1}` |
| `GET /jobs/{id}/results?view=summary` | `{"lines":{"read":100,"priced":98,"unavailable":2},"claims":{"flagged":1},"totals":[],"reasons":{"<code>":2},"chargeReview":{}}` |
| `GET /jobs/{id}/results?cursor=` | `{"items":[{"claim":"<id>","line":17,"estimates":[]}],"next":"<cursor>"}` |
| `GET /sources/{id}` | `{"sourceId":"<id>","publisher":"CMS","file":"<name>","url":"<link>","landingPage":"<link>","sha256":"<checksum>","retrieved":"<time>","release":"<name>","dataset":"<id>","fields":[{"member":"<file>","field":"<loaded field>","publishedName":"<name>","column":"C","start":null,"length":null}],"archivedCopy":{"available":false,"reason":"terms_do_not_permit","text":"<why>"}}` |
| `GET /sources/{id}/file` | The archived copy, streamed; `403` or `404` problem details with `reason` when it is not served |
| `GET /rule-coverage` | `{"rules":[{"id":"<rule>","system":"dmepos","name":"<name>","status":"implemented","evidence":"verified","limits":null,"sources":[]}]}` |
| `GET /cpt-status` | `{"mode":"none","channels":[]}` |
| `GET /mcp-connection` | `{"address":"https://<host>/mcp","signIn":true,"clientId":"<client-id>","cptCodes":false}` |
| `GET /api/about` | `{"version":"<version>","commit":"<sha>","dirty":false,"localBuild":false,"source":"<link>","engineVersion":"<version>","license":"AGPL-3.0-only"}` |

Admin endpoints follow the screens in [User interface](user-interface.md#administration) and are specified with their examples in B8.

## Errors and limits

| Status | When |
| --- | --- |
| `400` | Malformed input, with `errors[]` naming each field, up to 20 |
| `401`, `403` | Not signed in; wrong role |
| `404` | Unknown, or another identity's job |
| `409` with `Retry-After` | The first upload with this idempotency key is still arriving |
| `413` | A body over the [request limit](non-functional-requirements.md#design-values) |
| `422` | Estimate unavailable; an idempotency key reused with other inputs |
| `429` with `Retry-After` | Over the [rate limit](non-functional-requirements.md#design-values) |
| `503` with `Retry-After` | Breaking B is still starting and reads its data, with `reason: starting`; the database is unavailable; older data is already being read for other requests |

AI being unavailable never fails pricing; `/questions` and `/lookups` return `503` with a reason.

The [Idempotency-Key](https://datatracker.ietf.org/doc/draft-ietf-httpapi-idempotency-key-header/) header follows the Internet Engineering Task Force draft (draft -09, 2026-11-21, active when B6 checked it). The OpenAPI document is committed under `docs/reference/` and served by every instance, with the sign-in the API needs, at `/openapi/v1.json`. Breaking changes need a new version, announced by the `Deprecation` and `Sunset` headers.

## Batch jobs

```mermaid
stateDiagram-v2
  [*] --> validating : POST /jobs, 202
  validating --> rejected : not a usable file
  validating --> review
  validating --> queued : priceAll=true
  review --> queued : Price all
  queued --> running : worker takes a lease
  running --> complete
  running --> running : lease expired, retried
  running --> failed : attempts used up
  complete --> expired : retention ends
  failed --> expired : retention ends
  review --> expired : not queued in time
```

The owner can delete a job in any state, which removes its inputs and results.

```http
POST /api/v1/jobs HTTP/1.1
Idempotency-Key: 00000000-0000-0000-0000-000000000000
Content-Type: text/csv

line,code,modifier1,units,dateOfService,zip,charge
1,E0143,NU,1,2026-11-03,<zip>,<amount>
```

```http
HTTP/1.1 202 Accepted
Location: /api/v1/jobs/<id>
Retry-After: 5
```

Options are query parameters: `priceAll=true` skips review, and `provisional=true` accepts estimates as of a reference date; both default to false. `qpStatus` says whether the clinicians are qualifying Alternative Payment Model participants, `unknown` by default; once priced, the job's `dependsOnQpStatus` says whether that changes any line. Results come as a summary, pages by cursor, comma-separated values or newline-delimited JSON, always behind sign-in.

## MCP tools

At `/mcp`, over stateless Streamable HTTP (protocol revision 2026-07-28, and the initialize handshake for older clients), so any instance answers any call. Results are structured, and CMS prose, such as descriptions, sits in fields named `sourceText`, as data (MCP-02). Release names come from CMS link text, but discovery takes only text that matches the source definition's pattern, in at most 80 plain characters. Each tool calls the service its REST endpoint calls. Every MCP message counts toward the per-request rate limit, and each `request_load` toward the hourly load limit. A tool call over a limit, or made while data loads, is a tool error whose structured content is `{"error":"rateLimited"|"unavailable","retryAfterSeconds":<n>}` (API-03). Any other message over the limit gets HTTP `429` with `Retry-After`.

| Tool | Input | Output |
| --- | --- | --- |
| `search_codes`, `search_modifiers` | Text, date | `{"items":[{"code":"E0143","sourceText":{"description":"<long>","shortDescription":"<short>"},"matched":"words"}]}` |
| `get_required_inputs` | Lines | Inputs with reasons |
| `price` | As `POST /price`, up to the line cap | `{"outcome":"priced","estimate":<the REST result>}`, or `{"outcome":"unpriced","unpriced":<the problem's members>}` |
| `explain_price` | A pricing request and bundle ID | As `POST /explanations` |
| `get_glossary` | Term | As `GET /glossary` |
| `get_dataset_status` |  | As `GET /datasets` |
| `list_catalog`, `request_load`, `get_load_status` | Filter; release IDs or a year; load ID | As the REST catalog |
| `web_lookup` (paid; only if enabled) | Lines and fields | A preview and approval link; then per-field outcomes |

```json
{
  "name": "price",
  "arguments": {
    "lines": [
      {
        "id": "1",
        "code": "E0143",
        "modifiers": ["NU"],
        "dateOfService": "2026-11-03",
        "units": 1,
        "location": { "zip": "<zip>" }
      }
    ]
  }
}
```

A person confirms a paid lookup on a Breaking B page; the agent cannot (MCP-01). There are no admin, batch or upload tools: a request over the cap is refused, and from B9 the refusal points to REST batch jobs.

An agent's token is refused on every REST path. **Sign-in (MCP-03).** An unauthenticated call gets `401` with a `WWW-Authenticate` challenge naming the protected-resource metadata URL. The metadata takes its resource from `Mcp:Resource`, without which Production refuses to start, and its authorization server from the Entra tenant in `Mcp:TenantId`, which deployments set from B8. Interactive sign-in needs a custom domain verified in the tenant. Details: [ADR 0011](../adr/0011-sign-in.md), an architecture decision record.

## Names

One name per feature (DSN-05). The interface label may change; the field does not.

| Interface                        | REST and MCP                    |
| -------------------------------- | ------------------------------- |
| Fee schedule amount              | `amounts.feeSchedule`           |
| Allowed amount                   | `amounts.allowed`               |
| Estimated Medicare payment       | `amounts.medicarePayment`       |
| Estimated patient responsibility | `amounts.patientResponsibility` |
| Use this rate                    | `suppliedRate`                  |
| Price, Reprice                   | `POST /price`, `price`          |
| Available pricing dates          | `availablePricingDates`         |
| Other descriptions               | `descriptions`                  |
| Medicare data                    | `catalog`                       |
| Checks                           | `checks`                        |

## Entry points

These contracts are EP-07 and EP-08. The web app calls the same endpoints for EP-01 to EP-06 and EP-17, and to show and confirm EP-11 lookups. EP-09, EP-10 and EP-12 to EP-16 have no public contract.

## Related

- [Pricing engine](pricing-engine.md)
- [User interface](user-interface.md)
- [Functional requirements](requirements.md#api-and-mcp)
