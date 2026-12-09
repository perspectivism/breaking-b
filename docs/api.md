# REST API

How to call Breaking B's Representational State Transfer (REST) application programming interface (API): sign-in, requests, results, loading data, errors and the compatibility rules clients rely on. Every endpoint, field and an executed example: [REST API reference](reference/api.md).

CMS is the Centers for Medicare & Medicaid Services. HCPCS is the Healthcare Common Procedure Coding System.

## Contents

- [Sign-in](#sign-in)
- [Requests](#requests)
- [Results](#results)
- [When nothing can be priced](#when-nothing-can-be-priced)
- [Loading data](#loading-data)
- [Errors and limits](#errors-and-limits)
- [Compatibility](#compatibility)
- [Names](#names)
- [Related](#related)

## Sign-in

Every path under `/api` needs sign-in, and every path but `/api/about` and the license and notice under it a role: User, Admin or the API client application role. Microsoft Entra ID sign-in is not built yet. A local instance runs with development sign-in, which signs every request in as one user and refuses to start in Production.

## Requests

- JavaScript Object Notation (JSON) bodies; the search text and other inputs go in the body, never the Uniform Resource Locator (URL).
- Dates are `YYYY-MM-DD`. Money is a decimal string, such as `"80.00"`.
- A code is five letters or digits and a modifier two; surrounding spaces are trimmed and both are read in uppercase. Each field's rule and message are in `data/rules/input-shapes.json`, which the web app shares.
- One request prices up to 50 lines of one patient. Send more lines in several requests; batch jobs are not built yet.
- `POST /api/v1/required-inputs` takes the same lines and says which inputs each needs, and why, before you price.
- `POST /api/v1/locations/resolve` with `{"zip": "<zip>", "date": "<date>"}` says where a ZIP code is as pricing reads it: `found`, with its state, contractor and locality; `notFound` when the Centers for Medicare & Medicaid Services (CMS) file does not list it, which Breaking B never replaces with another ZIP code; or `noData` for a date without ZIP code data.
- Search results carry `descriptions`, every distinct description of the code with its type and source, the primary one first, and `matchedDescription` when the search matched another one.
- `compareDates` (two dates) or `dateRange` (`{"from": "<date>", "to": "<date>"}`, at most ten years) adds `comparison` to a priced result: the lines priced on each date, or over each span of days where the estimate stays the same ([Other dates](pricing-explanations.md#other-dates)).
- `GET /api/v1/account` names the signed-in account and its roles.
- `bundleId` from a result, sent back with the same body, replays it with the same data; `POST /api/v1/explanations` does the same and returns the step-by-step math.

```bash
curl -s https://<your-host>/api/v1/price -H 'Content-Type: application/json' -d '{
  "lines": [{ "id": "1", "code": "E0100", "modifiers": ["NU"], "dateOfService": "2026-05-01", "location": { "zip": "<zip>" } }]
}'
```

## Results

Each line has one estimate per payment system, each with the same six groups: `amounts`, `facts`, `checks`, `attention`, `references` and `trace`. What they mean and how they are worked out: [Pricing explanations](pricing-explanations.md). Every amount names its source: the CMS file and row, the policy parameter or the rule. `GET /api/v1/sources/{sourceId}` describes a cited file: its publisher, link, checksum, retrieval date, where each loaded field sits in it (`fields`: the published name, and the spreadsheet column or the fixed-width position), and `archivedCopy`, whether `GET /api/v1/sources/{sourceId}/file` serves this instance's archived copy and, if not, why. The copy streams through the application behind sign-in, and only where the publisher's recorded terms permit; the check runs on every download. `facts.dateBasis` says whether an estimate is for the requested date or a reference date.

Responses carry `Cache-Control: no-store`.

## When nothing can be priced

A single-line request with no amount at all gets `422` problem details with the reason, the dates Breaking B can price, the code's CMS coverage indicator (`coverage`), and `nextSteps` in priority order. Follow the first step you can take:

| `action` | What to do |
| --- | --- |
| `load` | Send its `request` to `POST /api/v1/catalog/loads`, follow the load, then price again |
| `referenceDate` | Price again with `referenceDates: [{ "lines": ["1"], "date": "<value>" }]` for a separately labeled estimate as of that date |
| `otherDate` | Price a date in `availablePricingDates` |
| `suppliedRate` | Send your own rate as `suppliedRate`, with `paymentSystem` set to `<value>`, for a separately labeled estimate |

In a request of several lines the same members sit on each line, and the response is `200`. Before any data is published, every line is `no_data_for_date`, with the loads the catalog offers.

## Loading data

`POST /api/v1/catalog/loads` with release identifiers (IDs) from `GET /api/v1/catalog` answers `202 Accepted`, a `Location` to follow and `Retry-After`. Follow the `Location` until `status` is `complete`, `partial` or `failed`; each release says `loading`, `loaded`, `failed` or `refused`, and why. A load of a release already loading joins it. Who may load is an Admin setting.

Send an `Idempotency-Key` header (1 to 255 characters) to retry safely, as the [Internet Engineering Task Force draft](https://datatracker.ietf.org/doc/draft-ietf-httpapi-idempotency-key-header/) describes:

- the same request with the same key returns the same load, with `200`;
- while the first is still running, `409` with `Retry-After`;
- the key with a different request, `422`.

A key belongs to the identity that sent it and is kept for a day.

## Errors and limits

Errors are problem details (Request for Comments (RFC) [9457](https://www.rfc-editor.org/rfc/rfc9457)) with a `type` such as `/problems/rate-limited`.

| Status | When |
| --- | --- |
| `400` | Invalid input; `errors[]` names each field, up to 20 |
| `401`, `403` | Not signed in; a role without access |
| `403` | Also: an archived copy whose terms do not permit serving it, with `reason` |
| `404` | Unknown, or another identity's load; an archived copy this instance does not hold |
| `409` | The first request with this idempotency key is still running |
| `413` | A body over 1 mebibyte (MiB) |
| `422` | Nothing can be priced; an idempotency key reused with a different request |
| `429` | Over the rate limit: 120 requests a minute for a person, 600 for an application, 10 loads an hour. Wait for `Retry-After` |
| `503` | Data is still loading at startup, or the database is unavailable. Wait for `Retry-After`. Also when older data is already being read for other requests |

## Compatibility

Version 1 is at `/api/v1`. Within a version, changes only add response fields and optional request fields. A removed or renamed field, a new required field or a changed meaning needs a new version; continuous integration (CI) compares the contract with the last release and fails on such a change. The contract is the OpenAPI document [reference/openapi.json](reference/openapi.json); every instance also serves it, without sign-in, at `/openapi/v1.json` (`/openapi` redirects there).

Clients must:

- ignore fields they do not know;
- treat an unknown value of a known field, such as a new reason code, as needing review, never as success.

A version being retired is announced with the `Deprecation` header ([RFC 9745](https://www.rfc-editor.org/rfc/rfc9745)) and, once a date is set, the `Sunset` header ([RFC 8594](https://www.rfc-editor.org/rfc/rfc8594)), at least 6 months ahead.

## Names

Each web app label maps to one field or endpoint here and one tool in the Model Context Protocol (MCP) server, which keep their names if the label changes.

| Web app | REST | MCP |
| --- | --- | --- |
| **Price**, **Reprice** | `POST /api/v1/price` | `price` |
| Search for a code or a service | `POST /api/v1/codes/search` | `search_codes` |
| Modifiers | `POST /api/v1/modifiers/search` | `search_modifiers` |
| Why am I being asked this? | `POST /api/v1/required-inputs`, `reason`, `rule`, `indicator` | `get_required_inputs`, `reason`, `rule`, `indicator` |
| Available pricing dates | `availablePricingDates` | `availablePricingDates` |
| Estimate unavailable | `422`, `reason` | `unpriced`, `reason` |
| ZIP code | `location.zip` | `location.zip` |
| Price by state instead | `location.state` | `location.state` |
| Part B deductible | `settings.deductible` | `settings.deductible` |
| Price as published on a date | `publishedAsOf` | `publishedAsOf` |
| Other descriptions | `descriptions` | `descriptions` |
| CMS coverage indicator, Not covered | `coverage`, `coverage.notCovered` | `coverage`, `coverage.notCovered` |
| Allowed amount | `amounts.allowed` | `amounts.allowed` |
| Attention | `attention` | `attention` |
| Checks | `checks`; `POST /api/v1/policy-evaluation` | `checks` |
| Show the math, **Copy calculation** | `trace`; `POST /api/v1/explanations` | `trace`; `explain_price` |
| Evidence: Summary, File rows | `source`; `GET /api/v1/sources/{id}`, `fields` | `source` |
| **Download archived copy** | `GET /api/v1/sources/{id}/file` | none: files are not served to agents |
| **Show provisional estimate(s)** | `offer`, `referenceDates` | `offer`, `referenceDates` |
| **Use your own rate**, Your rate for one unit | `suppliedRate` | `suppliedRate` |
| **Compare dates** | `compareDates`, `dateRange`, `comparison` | `compareDates`, `dateRange`, `comparison` |
| **Load data for** a date, **Load data and reprice** | `POST /api/v1/catalog/loads` | `request_load`, `get_load_status` |
| Medicare data | `GET /api/v1/catalog`, `GET /api/v1/datasets` | `list_catalog`, `get_dataset_status` |
| Glossary | `GET /api/v1/glossary` | `get_glossary` |

## Related

- [REST API reference](reference/api.md)
- [MCP server](mcp.md)
- [Pricing explanations](pricing-explanations.md)
- [Reason codes](reference/reason-codes.md)
- [API design](specification/api.md)
