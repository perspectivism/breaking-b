# REST API

How to call Breaking B's Representational State Transfer (REST) application programming interface (API): sign-in, requests, results, loading data, errors and the compatibility rules clients rely on. Every endpoint, field and an executed example: [REST API reference](reference/api.md).

CMS is the Centers for Medicare & Medicaid Services. HCPCS is the Healthcare Common Procedure Coding System.

## Contents

- [Sign-in](#sign-in)
- [Requests](#requests)
- [Results](#results)
- [When nothing can be priced](#when-nothing-can-be-priced)
- [Loading data](#loading-data)
- [CPT content](#cpt-content)
- [Bulk jobs](#bulk-jobs)
- [Payment reconciliation](#payment-reconciliation)
- [Questions and explanations](#questions-and-explanations)
- [Web lookup](#web-lookup)
- [Administration](#administration)
- [Errors and limits](#errors-and-limits)
- [Compatibility](#compatibility)
- [Names](#names)
- [Related](#related)

## Sign-in

Every path under `/api` needs sign-in, and every path but `/api/about` and the license and notice under it a role: User, Admin or the API client application role. A deployment uses Microsoft Entra ID: send `Authorization: Bearer <token>`.

| Caller | The token needs |
| --- | --- |
| A person, in the web app or their own program | The `app.access` scope, the web app's client identifier (ID) or one the operator lists in `Authentication:Entra:RestClientIds`, and a role |
| A program | The API client or Batch client application role, with no scope |
| Administration, `/api/v1/admin` | The web app's own token and the Admin role; nothing else |

### Get a token

A local instance needs none. On a deployment, for a program:

1. Register an application for it in the Entra tenant, or use a managed identity.
2. Give it a certificate or a federated credential, for example a workload identity. A token obtained with a client secret is refused.
3. A tenant administrator assigns its service principal the API client role of the Breaking B application, or Batch client for bulk jobs.
4. The program asks Entra for a token by [client credentials](https://learn.microsoft.com/entra/identity-platform/v2-oauth2-client-creds-grant-flow), best through a Microsoft Authentication Library (MSAL), with the scope `<Application ID URI>/.default`. The Breaking B application's registration shows its Application ID URI under **Expose an API**.
5. It sends the token as `Authorization: Bearer <token>` with each request, and asks for a new one before `expires_in` passes.

A person's own program signs the person in instead, with the scope `<Application ID URI>/app.access` and a client ID the operator lists in `Authentication:Entra:RestClientIds`.

A token for the Model Context Protocol (MCP) server is refused here ([ADR 0011](adr/0011-sign-in.md)). A local instance runs with development sign-in, which signs every request in as one user and refuses to start in Production.

Until an Admin finishes first-run setup, everything under `/api/v1` but `/api/v1/account` and administration answers `503` with type `/problems/setup-required`. `GET /api/v1/account` names the signed-in account and its roles, says whether setup is finished, and sets `noAdmin` when Entra shows no one holding the Admin role.

## Requests

- JavaScript Object Notation (JSON) bodies; the search text and other inputs go in the body, never the Uniform Resource Locator (URL).
- Dates are `YYYY-MM-DD`. Money is a decimal string, such as `"80.00"`.
- A code is five letters or digits and a modifier two; surrounding spaces are trimmed and both are read in uppercase. Each field's rule and message are in `data/rules/input-shapes.json`, which the web app shares.
- One request prices up to 50 lines of one patient. Price more as a [bulk job](#bulk-jobs).
- `POST /api/v1/required-inputs` takes the same lines and says which inputs each needs, and why, before you price.
- `POST /api/v1/locations/resolve` with `{"zip": "<zip>", "date": "<date>"}` says where a ZIP code is as pricing reads it: `found`, with its state, locality and A/B MAC, the Medicare contractor for Part A and Part B claims, by its Part B number and its name (its Part A number is another); `notFound` when the Centers for Medicare & Medicaid Services (CMS) file does not list it, which Breaking B never replaces with another ZIP code; or `noData` for a date without ZIP code data.
- A clinician's service that a critical access hospital bills for takes `setting` `criticalAccessHospital`; the hospital's own services answer `cost_based` ([critical access hospitals](payment-systems/critical-access.md)).
- A hospital outpatient line (`setting` `outpatientHospital`) takes the hospital's CMS Certification Number (CCN) in `location.ccn`. `POST /api/v1/hospitals/search` with `{"q": "<name, CCN or National Provider Identifier (NPI)>", "date": "<date>"}` finds it among the hospitals in CMS's outpatient impact file for the year, and those it leaves out that the outpatient Provider Specific File lists, at most 20; one that CMS's Hospital Enrollments does not name is found by its CCN or NPI only ([Hospital outpatient](payment-systems/opps.md#how-breaking-b-prices-it)).
- Search results carry `descriptions`, every distinct description of the code with its type and source, the primary one first, and `matchedDescription` when the search matched another one.
- `compareDates` (two dates) or `dateRange` (`{"from": "<date>", "to": "<date>"}`, at most ten years) adds `comparison` to a priced result: the lines priced on each date, or over each span of days where the estimate stays the same ([Other dates](pricing-explanations.md#other-dates)).
- `bundleId` from a result, sent back with the same body, replays it with the same data; `POST /api/v1/explanations` does the same and returns the step-by-step math, with `supplied` holding the steps of the scenario using supplied rates when the body has any.

```bash
curl -s http://127.0.0.1:8080/api/v1/price -H 'Content-Type: application/json' -d '{
  "lines": [{ "id": "1", "code": "E0100", "modifiers": ["NU"], "dateOfService": "2026-05-01", "location": { "zip": "<zip>" } }]
}'
```

This asks a local instance. On a deployment, use its own address and add `-H "Authorization: Bearer $TOKEN"` ([Get a token](#get-a-token)).

## Results

Each line has one estimate for each payment system that applies, and more where an answer is open:

- Estimates that differ in `setting` or `qpStatus` are alternatives. One of them is true, so never add them; send the `setting` of the line and `qpStatus` in `settings` to get one.
- Estimates that differ in `payee` are separate claims, the facility's and the clinician's, and Medicare pays both.
- `totals` has one entry for each payment system, payee, setting and status. To add a claim up across payment systems, take one setting, one status and one payee.
- An amount whose `status` is `scenarios` has no `value`: `scenarios` has one for a deductible that is met and one for a deductible that is not.

Each estimate has the same six groups: `amounts`, `facts`, `checks`, `attention`, `references` and `trace`, which is null unless the request has `include: ["trace"]`. What they mean and how they are worked out: [Pricing explanations](pricing-explanations.md). With the trace, every amount names its source: the CMS file and row, the policy parameter or the rule. Without it, `facts.rateSource` names the dataset and release of each rate. `GET /api/v1/sources/{sourceId}` describes a cited file: its publisher, link, checksum, retrieval date, where each loaded field sits in it (`fields`: the published name, and the spreadsheet column or the fixed-width position), and `archivedCopy`, whether `GET /api/v1/sources/{sourceId}/file` serves this instance's archived copy and, if not, why. The copy streams through the application behind sign-in, and only where the publisher's recorded terms permit; the check runs on every download. `facts.dateBasis` says whether an estimate is for the requested date or a reference date.

Responses carry `Cache-Control: no-store`.

## When nothing can be priced

A single-line request with no amount at all gets `422` problem details with the reason, the dates Breaking B can price, the code's CMS coverage indicator (`coverage`), any supplied rate that was not used with its reason (`refusedRates`), and `nextSteps` in priority order. Follow the first step you can take:

| `action` | What to do |
| --- | --- |
| `enterInput` | Correct or add the input its `parameter` names, such as `code` or `modifiers`, as `detail` says, then price again |
| `load` | Send its `request` to `POST /api/v1/catalog/loads`, follow the load, then price again |
| `referenceDate` | Price again with `referenceDates: [{ "lines": ["1"], "date": "<value>" }]` for a separately labeled estimate as of that date |
| `otherDate` | Price a date in `availablePricingDates` |
| `suppliedRate` | Send your own rate as `suppliedRate`, with `paymentSystem` set to `<value>`, for a separately labeled estimate |
| `webLookup` | Last, and only while web lookup is on for you: send the line and the fields it `fills` to `POST /api/v1/lookups` ([web lookup](#web-lookup)) |

In a request of several lines the same members sit on each line, and the response is `200`. So is the answer with `?preview=true`, even for one line: it serves rates shown while a person types, where a line with no rate yet is expected. Before any data is published, every line is `still_loading`: Medicare's files are on their way.

## Loading data

`POST /api/v1/catalog/loads` answers `202 Accepted`, a `Location` to follow and `Retry-After`. Follow the `Location` until `status` is `complete`, `partial` or `failed`; each release says `loading`, `loaded`, `failed` or `refused`, and why. A load of a release already loading joins it. Who may load is an Admin setting.

The body names one of:

- `releaseIds`: 1 to 50 release IDs from `GET /api/v1/catalog`, such as a release's `load` list;
- `year`: a calendar year, to load every release of it still to load, with those each needs, however many, and join those already loading; a release left mid-pipeline with nothing to join is loaded again only within the caller's load rights ([decision 0045](adr/0045-one-click-data-and-grounded-gaps.md)). A year with nothing to load or join is `400`.

Send an `Idempotency-Key` header (1 to 255 characters) to retry safely, as the [Internet Engineering Task Force draft](https://datatracker.ietf.org/doc/draft-ietf-httpapi-idempotency-key-header/) describes:

- the same request with the same key returns the same load, with `200`;
- while the first is still running, `409` with `Retry-After`;
- a request that ran past its 5-minute reservation, while a retry took the key, `409`: send it again to get the retry's load;
- the key with a different request, `422`.

A key belongs to the identity that sent it and is kept for a day.

## CPT content

Current Procedural Terminology (CPT, HCPCS Level I) codes and modifiers are licensed by the American Medical Association. A line with one is refused with `400`, naming the field, unless an Admin accepted the license and enabled CPT content for the caller's channel: the web app's token counts as the web channel, any other client as the REST API. Search leaves Level I results out on a channel that does not serve them. `GET /api/v1/cpt-status` gives the mode in force (`none`, `download` or `upload`) and the channels serving Level I content now, named as in [Names](#names). How the license and its permissions work: [Data licensing](data-licensing.md#cpt-content).

## Bulk jobs

A bulk job prices a comma-separated values (CSV) file, an 837 professional (837P) claim file or an 837 institutional (837I) outpatient claim file ([Bulk pricing and electronic data interchange (EDI)](bulk-and-edi.md)). It needs the User or Admin role, or the Batch client application role; each identity sees only its own jobs.

1. `POST /api/v1/jobs` with the file as the body (`application/octet-stream`, `text/csv`, `text/plain` or `application/edi-x12`; the format is read from the content; other types and compressed bodies are `415`). To compare an 835 that answers several 837P files, or several 837I files, send them one after another in one body, with the size of each in bytes, in order, such as `?fileSize=18211&fileSize=9120`: they make one job, and a position or a refusal names the file from the second on. Without the sizes each interchange counts as a file, though one file can hold several. Send an `Idempotency-Key` header so a retry after a lost response returns the same job: the job and the key's record are saved together, so a key never makes two jobs. An upload that stalls more than 5 minutes after its last byte loses the key to a retry, and is then answered `409` and its job dropped. `priceAll=true` queues the job at once, except an 837I job with a CCN found for its billing provider, which waits in review for the user to confirm it; `provisional=true` adds estimates as of a reference date; `qpStatus=qp` or `notQp` says whether the clinicians are qualifying Alternative Payment Model (APM) participants, for services from 2026, and without it both rates are priced. The answer is `202` with `Location`, once the whole file is read; a file that cannot be read, or whose every claim is skipped, is `422` with type `/problems/upload-rejected` and `job`, the refused job, which says why.
2. In `review`, `GET /api/v1/jobs/{id}/claims?flagged=true` lists the flagged claims; a line's `flag.input` names the input it still needs, such as `rentalMonth` or `patients`. `PATCH /api/v1/jobs/{id}` with `claims` saves edits, keeping a line's original values while they differ (a value outside the worksheet's rules is `400`, field by field; the place of service stays as read). An 837P line is located again for its payment system and date from the ZIP codes kept for its claim, unless the edit gives a `zip` or `state` other than the line's, which is kept ([ADR 0027](adr/0027-claim-locations.md)). An 837I line keeps its setting and takes the `ccn` the edit gives; the lines of one claim, those the edit leaves out included, take one CCN or none, otherwise `400` names `claims[i].lines` ([ADR 0039](adr/0039-opps-pricing.md)). One request is saved whole or not at all: a line that does not exist is `409`, with no edit saved and nothing queued. With `priceAll: true`, it queues the job ([ADR 0028](adr/0028-job-review.md)). `/skipped`, paged with `after`, and `/skipped.csv` list the skipped claims from review on.
3. `GET /api/v1/jobs/{id}` while `queued` or `running` carries `Retry-After`. Once `complete`: `/summary`; `/results`, paged with `after` and filtered by `status`, `flagged` and `reason`, whose first page has the `total` of matching lines; and the downloads `/results.csv`, `/summary.csv`, `/results.json` and `/results.ndjson` (in both JSON formats, `trace=true` adds each line's steps).
4. `DELETE /api/v1/jobs/{id}` deletes the job, its inputs and its results at once; otherwise they are deleted at the end of retention.

Codes, modifiers and ZIP codes are strings in every format. Job URLs carry only the job's opaque ID. Admins see every job's state, timing and counts at `GET /api/v1/admin/jobs`, never inputs or results.

## Payment reconciliation

An 835 remittance advice attached to an 837P or 837I job is compared with the job's estimates line by line ([payment reconciliation](bulk-and-edi.md#payment-reconciliation)). Never over MCP.

1. `POST /api/v1/jobs/{id}/remittances` with the 835 file as the body, while the job is in `review`, `queued`, `running` or `complete`: `202` with `Location` (`/api/v1/jobs/{id}/reconciliation`), or `200` when the same bytes are already attached. A CSV job, another state or an 11th file is `409` (`/problems/remittance-not-attachable`); a file that cannot be read, an 837 file included, is `422` (`/problems/upload-rejected`). It counts toward the hourly limit of loads and bulk jobs.
2. `GET /api/v1/jobs/{id}/reconciliation` gives the state (`queued`, `running`, `complete` or `failed`), with `Retry-After` while it waits, the counts by kind and status, the `totals` of what matches, was paid less or more than estimated and was denied, the same for each of the `codes` with something to check, the most money first, each file's claims read and skipped, and each transaction's total payment and provider-level adjustments, as reported. It runs once the job is `complete`, and again after each file; if the job fails, it fails too, with the reason, and so does any later attempt to compare again.
3. Once `complete`: `/reconciliation/lines`, the most money to check first, paged with `after` and filtered by `status`, `kind` and `code`, each row's `comparisons` one per estimate, with its steps when `trace=true`; and the downloads `/reconciliation.csv`, `/reconciliation-summary.csv`, `/reconciliation.json` and `/reconciliation.ndjson` (in both JSON formats, `trace=true` adds each estimate's steps). Before then, they are `409` (`/problems/reconciliation-not-complete`).
4. `PUT /api/v1/jobs/{id}/reconciliation` with `{"publishedAsOf": "2026-03-01"}` compares again with the releases published by that day; `null` returns to the job's own data. A day that is not yet today anywhere on Earth, later than the date at UTC+14 (Coordinated Universal Time plus 14 hours), is `400`.
5. `DELETE /api/v1/jobs/{id}/reconciliation` deletes the 835 files and the report at once; the job stays.

## Questions and explanations

`POST /api/v1/questions` asks artificial intelligence (AI) about one estimate (people only; an application gets `403`). Send `question`, up to 500 characters, with `request`, the body sent to `/price`, and `bundleId`, the one the result returned; name a `line` when the request is too large to send whole. A request with any `uploadMarked` field is `400`: send `questionId` instead, one of the predefined general questions the reference lists, with no request. Its answer is written, labeled `Breaking B's answer`, and needs no AI.

- Each sentence of `answer` is a `fact`, citing IDs listed in `citations`: a line, a trace step, a loaded file (open it with `GET /api/v1/sources/{id}`) or a passage of a CMS document or page, linked to the address Breaking B downloaded. Anything else is an `interpretation`. Every amount of the estimate is the engine's own sentence, not the model's. Sentences with an amount of money ($80, 80 dollars, USD 80) or a percentage that nothing they cite gives, sentences naming a code that was not sent, and citations to anything not sent, are removed, and so are web addresses.
- `codes` lists the codes the question asks for, or the closest, found by the same search as `POST /api/v1/codes/search` for the line's date of service.
- `webSearched: true` says the question was also searched for on the web. That happens when nothing Breaking B holds answers it and web lookup is on; it is paid. `searchedFor` is what was sent: the question, with the service it is about named by its description and code.
- `noSource: true` comes with a `notice` that begins "I couldn't find a CMS source for this." and says where Breaking B looked.
- "What changed since last year?", and what is wrong with the claim, what the patient owes for each line and which modifiers each line needs, are answered by the engine, labeled `Breaking B's answer`, with no AI.
- When the answer needed other inputs, such as a date of service a year earlier, `priceAgain` holds the change and the engine's `result`, a full price result, or a `problem` saying why it could not be priced.
- When AI cannot answer, `503` with type `/problems/ai-unavailable` and `reason`: `off`, `not_connected`, `signed_out`, `no_access` (Foundry refused the instance's account), `no_deployment` (no model under the name the instance uses), `search_refused` (Foundry refused the web search), `cut_off` (the answer reached the output token limit), `cpt`, `blocked` (Foundry's safety checks took the input for a prompt attack), `filtered` (another of Foundry's content filters stopped it), `busy` or `failed`; only `busy` and `failed` carry `Retry-After`. Pricing never depends on AI.

`POST /api/v1/codes/explain` with `code` and `date` (today when left out) says in plain language what the code is and what it is usually for, from the description shown for that date and general medical knowledge, also for people only. The answer, labeled `AI explanation`, carries the `original` description unchanged with its `source`; an explanation is written once per code, description, release and prompt version, and `cached` says it was. A code with no loaded description is `404` with `reason` `no_description`. A sentence about payment or coverage is left out. A reply that adds a web address or a dollar amount is not shown: `503` with `reason` `failed`.

What is sent, and the safeguards: [AI design](specification/ai.md#asking-about-a-price).

## Web lookup

When an Admin has turned it on, `POST /api/v1/lookups` looks up a missing code, description or rate on the web. It is paid, so it runs only with `approved: true`, sent after the user approved exactly the preview the same body returns without it.

- Send `request`, the body sent to `/price`, and `items`: a `line` with `fields` (`description`, `rate`, `priceReference`), or a new `line` label with `fields: ["code"]` and a `phrase`. A `priceReference`, for a service Medicare does not pay, may name a `provider`. Upload-marked lines are `400`.
- The preview lists each field as `eligible`, with `sent`, exactly the values that go to Foundry, or `notEligible` with the line's reason (for example, data to load first). A ZIP code is never sent; the state, contractor and locality it resolves to are.
- After approval, each field ends `found`, `noMatch`, `failed` or `skipped` (at the batch or daily limit), with a `reason`; `cached` means the findings were reused at no cost. A failed field never stops the others; send only what is still missing again, as a new approval.
- `externalFindings` hold each finding, once for each line it serves with that line's `line` and `mayUse` (identical lookups for several lines are merged into one), with its `source` (the page Breaking B fetched, its publisher and retrieval time), `status` `verified` or `unverified`, `unverifiedBecause`, a quote of at most 200 characters, and `expiresAt`. They are references, never amounts in a result. A price reference may also be `linkOnly`: a page to check, with no amount or quote; when there is no such page, its field is `noMatch` with the reason "Price reference unavailable". Show its `label`, which says it is excluded from Medicare totals.
- **Use this rate:** where `mayUse` is true, price again with `suppliedRate: {"source": "web_lookup", "findingId": "<id>"}` and no amount; Breaking B reads the amount from the finding. The estimate is a separate `supplied` result beside the default one. Another user's unverified finding, or an expired one, is `400`: "This web finding is no longer available. Run the lookup again."
- An application needs an Admin to list it under `ai.lookupApplications`, or gets `403`. With AI or web lookup off, `503` with `reason` `off`, `not_connected` or `lookup_off`.

An MCP agent's `web_lookup` call only asks: the person it acts for confirms on the page at `approvalUrl` within 10 minutes. The web app shows it with `GET /api/v1/lookup-approvals/{id}` and runs it with `POST`, which only its own token may call; a second confirmation is `409` with type `/problems/lookup-not-pending`.

How findings are checked, kept and shared: [AI design](specification/ai.md#web-lookup).

## Administration

`/api/v1/admin` is the web app's administration: setup, status, settings with export and import, the audit log, releases, source definitions and their edits, webhooks, role holders and CPT content. Its paths answer only the web app's own token with the Admin role, and each change is written to the audit log with the Admin's object ID. A refused change is `400` with type `/problems/admin-refused` and the reason. Every endpoint, with an example: [REST API reference](reference/api.md).

A source definition edit, from an Admin or a mapping pack, waits under `/api/v1/admin/mappings` until an Admin approves or rejects it; `POST /api/v1/admin/mappings/{id}/trial` first tries it on a held release. The next check reads a held release with an approved one ([Data pipeline](data-pipeline.md#mapping-packs)).

`POST /api/v1/admin/releases/{id}/proposal` asks AI to propose a mapping for a release held by a layout change ([Data pipeline](data-pipeline.md#when-cms-changes-something)); the answer names the waiting definition, its queued trial and what the model was unsure of. `POST /api/v1/admin/documents/{id}/analysis` asks which rules the changed passages of a CMS document may affect; `GET /api/v1/admin/documents` says how many passages changed. Analyses are listed at `GET /api/v1/admin/policy-analyses`, and `POST /api/v1/admin/policy-analyses/{id}/dismiss` sets one aside. Both are proposals for review: neither changes a rule, a definition or an amount. When AI cannot answer, `503` as in [Questions and explanations](#questions-and-explanations).

`POST /api/v1/admin/sources/{dataset}/location-search` looks on the web for a dataset's moved landing page, while its pages cannot be read and web lookup is on. Without `approved: true` it returns `sent`, the dataset's name and the release period, and nothing is sent. With it, each candidate ends `rejected`, `held` or `proposed` with a reason, and the first proposed page waits under `/api/v1/admin/mappings` as a new definition version (`proposal`). A candidate off the official sites is never fetched, and its address is not shown ([Data pipeline](data-pipeline.md#recovery)).

`POST /api/v1/admin/releases/{id}/import` takes the CMS file, as a form field named `file`, for a release held before its file was retrieved. Its body may be as large as the largest file a source definition allows; ingestion checks and loads it like a download ([Data pipeline](data-pipeline.md#when-cms-changes-something)).

## Errors and limits

Errors are problem details (Request for Comments (RFC) [9457](https://www.rfc-editor.org/rfc/rfc9457)) with a `type` such as `/problems/rate-limited`.

| Status | When |
| --- | --- |
| `400` | Invalid input; `errors[]` names each field, up to 20. Also a Level I code or modifier on a channel that does not serve CPT content, and a refused administration change |
| `401`, `403` | Not signed in; a role without access |
| `403` | Also: an archived copy whose terms do not permit serving it, with `reason` |
| `404` | Unknown, or another identity's load or job; an archived copy this instance does not hold; a job deleted or expired, or deleted while its upload was read (`/problems/job-gone`) |
| `409` | The first request with this idempotency key is still running; a job edited outside review (`/problems/job-not-in-review`), downloaded before it is complete (`/problems/job-not-complete`), or whose skipped claims are asked for while the file is read (`/problems/job-not-read`); an 835 the job cannot take (`/problems/remittance-not-attachable`), or a reconciliation report asked for before it is complete (`/problems/reconciliation-not-complete`); a lookup approval already confirmed or expired (`/problems/lookup-not-pending`) |
| `413` | A body over 1 mebibyte (MiB); a CPT description upload over 50 megabytes (MB); a bulk job file declaring more than 100 MB |
| `415` | A bulk job file of another media type, or compressed (`/problems/unsupported-media-type`) |
| `422` | Nothing can be priced; an idempotency key reused with a different request (`/problems/key-reused`); a bulk job file that cannot be read, including one that declares no length and passes 100 MB (`/problems/upload-rejected`) |
| `429` | Over the rate limit: 120 requests a minute for a person, 600 for an application, 10 loads and bulk jobs together an hour; or, on Azure, 1,200 a minute from one internet address without a valid sign-in. Wait for `Retry-After` |
| `503` | Breaking B is still starting (`reason: starting`), or the database is unavailable. Wait for `Retry-After`. Also when older data is already being read for other requests, until first-run setup is finished (`/problems/setup-required`), and when AI cannot answer (`/problems/ai-unavailable`, [Questions and explanations](#questions-and-explanations), [Web lookup](#web-lookup)) |

A `null` counts as the field left out. A `null` inside a list, or in a field that needs a value, and the NUL character anywhere in a request are `400`, naming the field.

## Compatibility

Version 1 is at `/api/v1`. Within a version, changes only add response fields and optional request fields. A removed or renamed field, a new required field or a changed meaning needs a new version; continuous integration (CI) compares the contract with the last release and fails on such a change. The contract is the OpenAPI document [reference/openapi.json](reference/openapi.json); every instance also serves it at `/openapi/v1.json` (`/openapi` redirects there), with the sign-in the API needs. An Admin can download it on the **Status** page, under **Tools and addresses**.

Clients must:

- ignore fields they do not know;
- treat an unknown value of a known field, such as a new reason code, as needing review, never as success.

A version being retired is announced with the `Deprecation` header ([RFC 9745](https://www.rfc-editor.org/rfc/rfc9745)) and, once a date is set, the `Sunset` header ([RFC 8594](https://www.rfc-editor.org/rfc/rfc8594)), at least 6 months ahead.

## Names

Each web app label maps to one field or endpoint here and one tool in the Model Context Protocol (MCP) server, which keep their names if the label changes.

| Web app | REST | MCP |
| --- | --- | --- |
| A line's Medicare rate, before pricing | `POST /api/v1/price?preview=true`, `amounts.feeSchedule` | `price` |
| **Denied** on a line | The same, `amounts.allowed` of 0 with its reason in `facts.defaults` | `price`, the same fields |
| **Price claim**, **Reprice claim** | `POST /api/v1/price` | `price` |
| Search for a code or a service | `POST /api/v1/codes/search`; `byCode`, `load`; `step` and `meaningLater` for a list that shows as it fills | `search_codes`, `byCode`, `load`; always the whole list, so there is no `step` |
| **Close matches** | The same, `items[].matched` of `meaning` or `similar` | `search_codes`, the same field |
| Modifiers | `POST /api/v1/modifiers/search` | `search_modifiers` |
| Why am I being asked this? | `POST /api/v1/required-inputs`, `reason`, `rule`, `indicator` | `get_required_inputs`, `reason`, `rule`, `indicator` |
| Available pricing dates | `availablePricingDates` | `availablePricingDates` |
| Estimate unavailable | `422`, `reason` | `unpriced`, `reason` |
| ZIP code | `location.zip` | `location.zip` |
| Hospital, searched by name, CCN or NPI | `POST /api/v1/hospitals/search` | none: the CCN is passed directly ([open item 76](open-items.md)) |
| Hospital: the CCN of the one chosen | `location.ccn` | `location.ccn` |
| County, searched by name, FIPS code or CBSA | `POST /api/v1/counties/search` | none: the CBSA is passed directly |
| County: the core-based statistical area (CBSA) it lies in | `location.cbsa` | `location.cbsa` |
| None: the worksheet asks for the ZIP code | `location.state` | `location.state` |
| Part B deductible | `settings.deductible` | `settings.deductible` |
| Other descriptions | `descriptions` | `descriptions` |
| CMS coverage indicator, Not covered | `coverage`, `coverage.notCovered` | `coverage`, `coverage.notCovered` |
| Allowed amount | `amounts.allowed` | `amounts.allowed` |
| Attention | `attention` | `attention` |
| Checks | `checks`; `POST /api/v1/policy-evaluation` | `checks` |
| Show the math, **Copy calculation** | `trace`; `POST /api/v1/explanations` | `trace`; `explain_price` |
| Where a number came from, file rows | `source`; `GET /api/v1/sources/{id}`, `fields` | `source` |
| Supplied by an Admin | `GET /api/v1/sources/{id}`, `suppliedBy`: `import` (otherwise `download`) | none: results give `sourceId`; its provenance is read through REST |
| CPT content, Showing now: Web app, REST API, Bulk results and exports, Archived file downloads, MCP server | `GET /api/v1/cpt-status`, `channels`: `web`, `rest`, `exports`, `archivedFiles`, `mcp` | none |
| **AI assistants**: the commands, the address, CPT codes | `GET /api/v1/mcp-connection`, `address`, `signIn`, `clientId`, `cptCodes` | none |
| **Download archived copy** | `GET /api/v1/sources/{id}/file` | none: files are not served to agents |
| **Estimate with earlier rates** | `offer`, `referenceDates` | `offer`, `referenceDates` |
| **Use your own rate**, Your rate for one unit | `suppliedRate` | `suppliedRate` |
| **Explain … in plain language** | `POST /api/v1/codes/explain` | none: agents read the descriptions themselves |
| **Ask about this price** | `POST /api/v1/questions` | none: agents ask their own model |
| **Not listed? Find the code with AI**, **Look up missing information**, Will be sent to Foundry | `POST /api/v1/lookups`, `lines`, `fields` | `web_lookup` |
| **Approve and look up** | `GET /api/v1/lookup-approvals/{id}`, `POST /api/v1/lookup-approvals/{id}` | `web_lookup` returns the approval; a person confirms it on the web app |
| **Use this rate** | `suppliedRate.source`: `web_lookup`, `findingId` | `suppliedRate.source`: `web_lookup`, `findingId` |
| Releases: **Propose a mapping** | `POST /api/v1/admin/releases/{id}/proposal` | none |
| Documents: **Analyze changes**, Analyses, **Set aside** | `POST /api/v1/admin/documents/{id}/analysis`, `GET /api/v1/admin/policy-analyses`, `POST /api/v1/admin/policy-analyses/{id}/dismiss` | none |
| Sources: **Search the web for the new page · Paid lookup**, **Approve and search** | `POST /api/v1/admin/sources/{dataset}/location-search` | none |
| **Compare dates** | `compareDates`, `dateRange`, `comparison` | `compareDates`, `dateRange`, `comparison` |
| **Load data for** a date, **Load data and reprice** | `POST /api/v1/catalog/loads` | `request_load`, `get_load_status` |
| Medicare data | `GET /api/v1/catalog`, `GET /api/v1/datasets` | `list_catalog`, `get_dataset_status` |
| Glossary | `GET /api/v1/glossary` | `get_glossary` |
| Bulk jobs: **Choose claim file**, use earlier rates | `POST /api/v1/jobs`, `provisional` | none: batch jobs are not offered to agents |
| Bulk jobs: **Check what Medicare paid**, **Are the clinicians qualifying Alternative Payment Model (APM) participants?**, **Compare payments** | `POST /api/v1/jobs` with the claim files one after another, `qpStatus`, `POST /api/v1/jobs/{id}/remittances`, `PATCH /api/v1/jobs/{id}`, `priceAll` | none |
| Bulk job: **Edit claim**, Rental month, Patients on the trip, Hospital CCN, **Save edits**, **Price all** | `GET /api/v1/jobs/{id}/claims`, `flag.input`, `PATCH /api/v1/jobs/{id}`, `claims`, `rentalMonth`, `patients`, `claims[].lines[].fields.ccn`, `priceAll` | none |
| Bulk job: Claims skipped, **More skipped claims**, **Skipped claims (CSV)** | `GET /api/v1/jobs/{id}/skipped`, `after`, `GET /api/v1/jobs/{id}/skipped.csv` | none |
| Bulk job: Summary, Lines, **Delete job** | `GET /api/v1/jobs/{id}/summary`, `GET /api/v1/jobs/{id}/results`, `DELETE /api/v1/jobs/{id}` | none |
| Bulk job: Estimate unavailable, Priced with earlier rates, Lines included | `status` `unavailable`, `provisional`; `totals[].included`, `excluded`, `referenceDate`, `geography` | none |
| Bulk job: Downloads, Include each line's steps | `results.csv`, `summary.csv`, `results.json`, `results.ndjson`, `trace` | none |
| Administration: Status, Needs attention, Available pricing dates, Bulk jobs | `GET /api/v1/admin/status`, `warnings`, `availablePricingDates`, `jobs`; `GET /api/v1/admin/jobs` | none: administration is not offered to agents |
| Releases, Sources, Waiting for a decision, Settings, Webhooks, Licenses, CPT content | `GET /api/v1/admin/releases`, `GET /api/v1/admin/sources`, `GET /api/v1/admin/mappings`, `GET /api/v1/admin/settings`, `GET /api/v1/admin/webhooks`, `GET /api/v1/admin/licenses`, `GET /api/v1/admin/cpt` | none |
| Setup: **I accept**, **Accept all and start pricing**, **Accept all**, **Finish setup** | `GET /api/v1/admin/setup`, `GET /api/v1/admin/licenses`, `POST /api/v1/admin/setup` with the CPT license, `POST /api/v1/admin/licenses/acceptances` for the others, `POST /api/v1/catalog/loads` with `year` | none |
| Settings: **Save changes**, once for each section changed | `PUT /api/v1/admin/settings/{section}`, `section`: `ingestion`, `retention`, `ai` | none |
| Settings: **Export settings**, Import a settings file | `GET /api/v1/admin/settings/export`, `POST /api/v1/admin/settings/import` | none |
| Releases: **Approve**, **Reject**, **Retry**, **Dismiss this note** (`keep`), **Roll back** | `POST /api/v1/admin/releases/{id}/commands`, `action`: `approve`, `reject`, `retry`, `keep`, `roll_back` | none |
| Releases: **Supply the file** | `POST /api/v1/admin/releases/{id}/import` | none |
| Sources: **Move landing pages** | `PUT /api/v1/admin/sources/{dataset}/landing-pages` | none |
| Sources: **Edit definition**, **Save for approval** | `GET /api/v1/admin/sources/{dataset}/definition`, `POST /api/v1/admin/mappings` | none |
| Sources: **Try on** a release, **Approve**, **Reject** | `POST /api/v1/admin/mappings/{id}/trial`, `POST /api/v1/admin/mappings/{id}/decision` | none |
| Licenses: **Accept selected and load data** | `POST /api/v1/admin/licenses/acceptances` with `channels` and `aiUse`, `POST /api/v1/catalog/loads` with `year` | none |
| Licenses: **Save places** | `POST /api/v1/admin/licenses/acceptances` with `channels` and `aiUse` | none |
| Licenses: **Withdraw** | `DELETE /api/v1/admin/licenses/{license}/acceptance` | none |
| CPT content: **Accept the license** | `POST /api/v1/admin/cpt/acceptance`, `mode`: `download`, `upload` | none |
| CPT content: Where CPT codes show, **Save places** | `PUT /api/v1/admin/cpt/channels` | none |
| CPT content: AI use of CPT content, **Allow**, **Withdraw** | `POST /api/v1/admin/cpt/ai`, `DELETE /api/v1/admin/cpt/ai/{destination}` | none |
| CPT content: Uploaded descriptions, **Upload** | `POST /api/v1/admin/cpt/uploads` | none |
| CPT content: **Withdraw the license**, Remove all CPT content | `DELETE /api/v1/admin/cpt/acceptance`, `POST /api/v1/admin/cpt/removal` | none |
| Webhooks: **Add**, **Remove**, **Send a test** | `POST /api/v1/admin/webhooks`, `DELETE /api/v1/admin/webhooks/{id}`, `POST /api/v1/admin/webhooks/{id}/test` | none |
| Roles, Audit log: Action, **Older** | `GET /api/v1/admin/roles`, `GET /api/v1/admin/audit`, `action`, `before` (REST also filters by `from`, `to` and `actor`) | none |

## Related

- [REST API reference](reference/api.md)
- [Bulk pricing and EDI](bulk-and-edi.md)
- [MCP server](mcp.md)
- [Pricing explanations](pricing-explanations.md)
- [Reason codes](reference/reason-codes.md)
- [API design](specification/api.md)
