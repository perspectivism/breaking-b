# Threat model

What could be attacked in Breaking B, what stops it, and the test that proves it. **Version 22 (Prompt Shields):** both setup scripts make a guardrail that blocks attacks in prompts and documents and give it to every model deployment (F-1). **Version 21 (pasted rows):** rows pasted or imported into the worksheet count as typed: they can be asked about and kept in the tab's draft, without the columns dropped in the browser (W-2, W-6, B-3; [decision 0091](../adr/0091-pasted-rows-count-as-typed.md)). **Version 20 (second review of the Azure deployment):** the rights a pipeline's identity keeps are named (O-8), a rerun keeps the release's commit (O-10), and teardown names every record of its own it leaves (O-13). **Version 19 (review of the Azure deployment):** Flux installs a release's chart by digest (O-10), teardown finds the address records of names and zones given up (O-13), and the accepted risks name the resources with public addresses and what earlier deployers keep. **Version 18 (before the first Azure deployment):** Grafana has an address, an Entra application and a view-only role of its own (G-1); nothing in the cluster can change DNS (O-13); the API description and health checks are not public (A-9); requests without a sign-in are limited by internet address (A-5); AI requests have a daily limit (F-5). **Version 17 (AI cost):** `api` reads Microsoft's public price list daily while AI is on; it sends only the Azure region, and a wrong answer can change only the cost shown to Admins (F-13). **Version 16 (questions):** a web search for a question names the service and code it is about, and nothing else of the claim (W-9). **Version 15 (explanations):** the explanation of a code with a clipped description reads up to three web pages of any publisher, sending only the code and its description (W-9, F-1). **Version 14 (questions):** a question nothing here answers is searched for on the web at once, sending only its words, and an answer never names a code that was not sent (W-9, F-2). **Version 13 (independent review):** a fetched page or PDF is refused above limits on what it unpacks to (F-12), answers to an HTTPS address keep the browser on HTTPS (W-10), and a plain amount without a dollar sign in a model's answer is checked too (F-2). **Version 12 (maintainer review):** Grafana's metrics page, which answers without sign-in, is off, and its content security policy is on (G-1). **Version 11 (milestone F1, independent review):** a web rate, description or provider price is verified only by its own row, column or heading (F-11); a provider's name is checked for Level I content before it is sent (F-10); findings are stored only under recorded terms (F-6); an edit cannot leave a pricing table without a file (I-9), and checks cover swapped anesthesia columns and misplaced ambulance amounts (I-2); minutes in an upload are never priced as units (B-14). **Version 10 (milestone F1):** a load request joins an Admin's approval or retry and adds a load only within the caller's rights (I-11); questions send the engine's reasons for a result (F-2); a web rate is verified only on what the page itself shows, keeps the page's qualifiers, and is used only as a kind of Medicare rate (F-11); a numeric modifier makes a lookup Level I content (F-10); a date copied to a new worksheet line keeps its upload mark (B-3); Prometheus and kube-state-metrics read pods in the release's namespace only (G-4). **Version 9 (milestone G1):** 835 remittance files attached to bulk jobs for payment reconciliation added (B-1, B-2, B-12, B-13). **Version 8 (milestone B12):** ingestion, the database, the REST API, the MCP server, the web app, administration, bulk jobs, AI features, web lookup, local AI setup, telemetry and alerts are built (EP-01 to EP-11 and EP-15 to EP-17); the Grafana and Prometheus configuration (EP-13), the Helm chart, the Bicep templates, the Flux configuration, `deploy.sh`, `teardown.sh` and the database tunnel (EP-12, EP-14) are written and tested against fakes and renderings, not yet against Azure; everything else is designed. A test named as a class, such as `DownloaderTests`, exists; any other is planned. Each milestone that adds attack surface updates this document (SEC-01).

Abbreviations: application programming interface (API), artificial intelligence (AI), Azure Kubernetes Service (AKS), Centers for Medicare & Medicaid Services (CMS), comma-separated values (CSV), Content Security Policy (CSP), Current Procedural Terminology (CPT), electronic data interchange (EDI), Kubernetes Event-driven Autoscaling (KEDA), megabytes (MB), Model Context Protocol (MCP), OpenTelemetry Protocol (OTLP), protected health information (PHI), Representational State Transfer (REST), server-side request forgery (SSRF), Structured Query Language (SQL).

## Contents

- [Assets](#assets)
- [Who might attack](#who-might-attack)
- [Data flows and trust boundaries](#data-flows-and-trust-boundaries)
- [Entry points](#entry-points)
- [Threats by component](#threats-by-component)
- [Accepted risks](#accepted-risks)
- [Outside this model](#outside-this-model)
- [Related](#related)

## Assets

| Asset | Where | Harm if lost |
| --- | --- | --- |
| PHI in uploads | Memory while read; listed fields in `job` until expiry; backups until they expire | Patients' privacy |
| Licensed CPT content | `ref`, `search`, archive, memory | Breach of a license |
| Pricing integrity | `release`, `ref`, snapshots, engine | Wrong prices, trusted |
| Admin settings and attestations | `ops` | Limits, licensing and publishing controls bypassed |
| Azure identities | Workload identity, Entra, GitHub | Control of data or spending |
| AI allowance | Counters and ledger in `ops` | Cost |
| Release channel | GitHub releases, container registry | Every instance |

## Who might attack

An outsider on the internet; a signed-in user reaching for others' data or Admin powers; a compromised API client; an author of a web page or document that a model reads; anyone who can alter a file in transit or at its source; a careless operator. A malicious Admin or Azure owner is [outside this model](#outside-this-model).

## Data flows and trust boundaries

Boxes are trust boundaries; every arrow that crosses one is checked on arrival.

```mermaid
flowchart LR
  subgraph net[Internet, untrusted]
    user([User browser])
    admin([Admin browser])
    client([API or Batch client])
    agent([AI agent])
    cms[CMS and contractor sites]
    pages[Publisher pages]
    gh[GitHub: releases, images, chart, deploy workflow]
    hook[Admin's webhook]
  end
  subgraph opm[Operator's machine]
    op([Operator])
    local[Local instance]
  end
  subgraph ms[Microsoft services]
    entra[Entra ID]
    msgraph[Microsoft Graph]
    arm[Azure Resource Manager]
    foundry[Foundry]
    websearch[Web search]
    pricelist[Azure price list]
  end
  subgraph cluster[AKS cluster]
    gw[Gateway]
    kube[API server]
    subgraph app[Web-facing]
      api[api: web, REST, MCP]
      graf[Grafana]
    end
    subgraph back[No inbound traffic]
      worker[worker]
      ingest[ingest]
      migrate[migrate]
      prom[Prometheus]
      flux[Flux and nodes]
      keda[KEDA]
    end
  end
  subgraph data[Private data]
    pg[(PostgreSQL)]
    blob[(CMS archive)]
  end

  user -->|EP-01 EP-02 EP-03 EP-04 EP-05 EP-17, EP-07| gw
  admin -->|EP-06, EP-13| gw
  client -->|EP-07| gw
  agent -->|EP-08| gw
  gw --> api
  gw --> graf
  graf --> prom
  api --> pg
  api --> blob
  worker --> pg
  ingest -->|EP-09| pg
  ingest --> blob
  migrate --> pg
  cms -->|EP-10| ingest
  gh -->|EP-15| ingest
  pages -->|EP-11 pages| api
  foundry -->|EP-11 findings, answers| api
  api -->|through the egress gate| foundry
  ingest -->|embeddings| foundry
  foundry --> websearch
  api --> hook
  ingest --> hook
  api -->|role list| msgraph
  pricelist -->|model prices| api
  entra -. tokens .-> api
  entra -. tokens .-> graf
  gh -->|signed chart, images by digest| flux
  gh -->|EP-12 federated deploy, optional| arm
  keda --> pg
  api -->|alerts| prom
  api -->|OTLP metrics| prom
  worker -->|OTLP metrics| prom
  ingest -->|OTLP metrics| prom
  prom -->|node and pod metrics| kube
  op -->|EP-12| arm
  arm --> kube
  op -->|EP-14 tunnel| kube
  kube -->|EP-14 read-only| pg
  op -->|EP-16| foundry
  local -->|browser or device-code sign-in as the runtime identity| foundry
```

## Entry points

| Entry point | Trusted? | Main checks | Main threats |
| --- | --- | --- | --- |
| EP-01 Search | Signed-in user | Length limits, parameterized SQL, rate limit | A-1, A-5 |
| EP-02 Worksheet | Signed-in user | Validation, line cap, no storage | A-5, W-1, W-2 |
| EP-03 CSV, EP-04 EDI (837 files, and 835 files attached to their jobs) | Signed-in user; content untrusted | Streaming, size and structure limits, listed fields | B-1 to B-13 |
| EP-05 Ask | Signed-in user; content untrusted | Egress gate, read-only tools | F-1 to F-5 |
| EP-06 Admin | Admin | Role, audit, license attestations, including the license checklist ([decision 0047](../adr/0047-license-checklist.md)); AI proposals wait for review | A-2, A-3, D-3, F-8, I-8, I-9 |
| EP-07 REST | User or application token | Role per endpoint, rate limit | A-1 to A-6 |
| EP-08 MCP | User or application token; the agent is untrusted | The same, no admin or upload tools | M-1 to M-4 |
| EP-09 Schedule and loads | The system; loads asked for by users | Eligibility, queue limits, one writer | I-5 |
| EP-10 CMS files | Untrusted | Allowlist, size, layout, change bounds | I-1 to I-4, I-8 |
| EP-11 Web lookup | Untrusted | SSRF checks, deterministic verification | F-3, F-6, F-7, F-9, F-10, F-11, F-12 |
| EP-12 Deployment | Operator | Preview, confirmation, pinned release, signed chart | O-1 to O-3, O-10 to O-14 |
| EP-13 Grafana | People given its Viewer role | Entra only, view only | G-1 |
| EP-14 Database access | Operator | Entra, read-only, no `job`, temporary address and relay pod | O-4, O-6, O-9 |
| EP-15 Mapping packs | Untrusted data | Checksum, schema, validation, approval | I-6 |
| EP-16 Local AI setup | Operator | Confirmation, one narrow role | O-5 |
| EP-17 Catalog | Signed-in user | As EP-09 | I-5, W-1 |

## Threats by component

Type is STRIDE: **S**poofing, **T**ampering, **R**epudiation, **I**nformation disclosure, **D**enial of service, **E**levation of privilege. A component's missing letters do not apply or are covered where noted. Tests name a suite from the [testing strategy](../specification/testing.md#suites).

### Web app

| ID | Type | Threat | Mitigation | Test (planned) |
| --- | --- | --- | --- | --- |
| W-1 | T, E | Script injected through a description, file value or model answer | Angular escaping, no raw HTML, a Content Security Policy that allows only this origin and a nonce made for each page load, plus the Entra sign-in authority for connections and the sign-in frame when Entra is configured | Browser: `InjectionTests`, markup in a code description, a release name and detail, and a pasted cell shows as text and nothing runs or loads; `ShellTests`: nothing refused under the policy; API: `HostTests`, the policy on the page and on every other response |
| W-2 | I | Drafts or results left in browser storage or a cache | Worksheets with values from an uploaded file never saved; a draft holds only inputs, for its account and until sign-out; `no-store` | Browser: `AiTests`, no worksheet data in storage after a claim is opened from a job; `ImportTests`, a draft never holds a dropped column; API: cache headers |
| W-3 | S, T | Another site acts through a signed-in browser, or frames the app | Bearer tokens, not cookies, for the API; framing refused | API: no endpoint accepts a cookie; header test |
| W-4 | I | A token is stolen from the page | CSP, which lets the page connect only to this origin and the Entra sign-in authority; tokens kept in session storage by Microsoft's library and short-lived | API: header test |
| W-5 | I | The next person on a shared browser sees a worksheet draft | Drafts hold inputs only, in the tab's session storage, for the account that saved them; sign-out deletes them in every tab and leaves only a time, and a draft older than it is never restored ([ADR 0023](../adr/0023-worksheet-state.md)) | Browser: `WorksheetTests`, other account, sign-out in another tab, Back, a reopened tab |
| W-6 | I | Pasted or imported rows carry patient details, such as a name column, to the server | Rows are read in the browser; only pricing columns are kept, every other column is dropped before anything is sent, and a cell that fails its check is never sent | Unit: `rows.spec.ts`; Browser: `ImportTests`, no request carries a dropped column |
| W-7 | T | An exported CSV runs a formula when opened in a spreadsheet | Values that start a formula are escaped with a leading apostrophe | Unit: `rows.spec.ts`, an exported description |
| W-8 | I | Compressed responses leak a secret through their size (CRIME, BREACH) | Only the built scripts and styles are compressed: they hold no secret and nothing from the request; pages and API answers never are | Browser: `BudgetTests`, which responses are compressed |
| W-9 | T, I | A paid lookup runs, or a web rate enters an estimate, without the user choosing it | A typed question is searched for only while web lookup is on and nothing here answers it, takes a request slot, and sends its words with the service and code they are about, never a date, place or amount, which the box says beforehand; an explanation searches once per code, only for a clipped description, sending the code and its description, which Settings says; every other lookup shows its preview, headed **Will be sent to Foundry**, and sends nothing until approved, once; results offer it only while web lookup is on for the account and never for upload-marked lines; **Use this rate** starts unticked, and the server reads the amount from the caller's own finding | Browser: `AiTests` (nothing sent before approval, the ZIP code not in the preview, Use this rate unticked); API: `WebLookupTests` (no step for upload-marked lines or with lookup off), `QuestionTests` (only the question and its service sent to search, none with lookup off), `CodeExplanationTests` (one search for a clipped description, none for a full one) |
| W-10 | S, I | Someone on the network answers a first visit over plain HTTP in the instance's place | Where the instance has an HTTPS address, every answer carries `Strict-Transport-Security` for a year, so a browser that has opened it once never uses HTTP again; the very first visit is not covered | API: `HostTests`, present with an HTTPS address and absent without |

Denial of service and repudiation: see the API.

### API

| ID | Type | Threat | Mitigation | Test (planned) |
| --- | --- | --- | --- | --- |
| A-1 | T | SQL or pattern injection | Parameterized SQL; no user patterns | Integration: hostile search strings; CI check: analyzer |
| A-2 | S, E | Forged token, or a role used beyond its rights | Token checks; deny by default; role per endpoint; administration only with the web app's own token and the Admin role; a program's token obtained with a client secret refused | API: `EntraTests`, wrong audience, issuer, key and expired tokens refused, a client-secret program token refused, and each channel's scope and client rules; `AdminTests`, every other role refused |
| A-3 | R | An Admin denies a change | Audit entry in the same transaction, with the Admin's object ID and the old and new values; `api` can add entries, never change or delete them | `SchemaTests`: the role cannot change the audit; API: `AdminTests`, settings, imports, license and removal entries |
| A-4 | I | One caller reads another's job, or an ID is guessed | Owner check; unguessable IDs; `404` for others | `JobApiTests`: cross-user and cross-application reads refused |
| A-5 | D | Flooding or very large requests | Shared rate limits on every `/api` request and `/mcp` message; behind the gateway, 1,200 requests a minute from one internet address without a valid sign-in, files of the web app included, counted by each pod in a fixed amount of memory ([decision 0087](../adr/0087-less-trust-on-azure.md)). Many addresses together can still pass it, which Azure's network protection only partly covers; 1 MiB body, 50-line and 20-error caps; at most two older snapshots in memory, those being read included, and a third read refused; cutoffs keyed by their releases, never by the day asked for, and replays by bundle; a request waiting on a read holds no connection. Pricing itself works in memory on at most 50 lines; hospital and county search read the loaded snapshot in memory, take at most 100 characters and return at most 20 items; a historical comparison prices those lines on two dates, or on each day in a range where an estimate can change, refused when the range spans more than ten years or has more than 60 such days | API: `HostTests` (the address limit, a refused token counted, a file asked for with a made-up token too, a limit on the counts kept, private addresses not); body, line and error caps; `HospitalSearchTests`, `CountySearchTests`, an empty or too long search refused; comparison fields, and a range with more than 60 change days refused (`Comparison_fields_are_checked`); browser: the refusal shown with its reason (`A_range_with_too_many_changes_is_refused_with_the_reason`); MCP: a flood of tool listings refused; Ingestion: a third older read refused without evicting the cache, and requests waiting on one read with a two-connection pool; host test: one limit across pods |
| A-6 | I | Upload values or prices in logs, URLs or errors | Values in bodies only; structured logs without inputs; job URLs carry only opaque IDs | `JobApiTests`: a sentinel claim value absent from every log line after upload, pricing and download |
| A-7 | E | Development sign-in left on in production | Refuses to start | API: startup test |
| A-8 | I, T | A caller reuses another's idempotency key to learn or replace what that request made | Keys belong to the identity that sent them; a different request with a key is refused | API: the same key from two identities makes two loads; a changed body is refused |
| A-9 | I | What answers without a sign-in helps an attacker | The API description needs the API's sign-in; health checks are `404` through the public address. What stays open says nothing about the data or the instance's state: the page and its files, build details and the MCP sign-in metadata, which clients read before signing in | API: `HostTests`, the contract refused without a sign-in in Production, health closed at the public address |
| A-10 | I, E | An archived copy is served against its terms, with Level I content, or from outside the archive | Terms and Level I checked on every download, so a later withdrawal applies to an older link; the file is found by its recorded checksum, never a path from the request; streamed behind sign-in, never as a pre-signed link or over MCP | API: `SourceTests` |
| A-11 | I | `GET /api/v1/account` names someone other than the caller | No parameters: the ID and roles come from the caller's own token | API: `CatalogApiTests` |
| A-12 | D, I | An Admin's CPT upload is made to exhaust the instance, or its content leaks through errors | Admin and the web app's token only; 50 MB and 200,000 rows; read by a CSV library in memory; a problem names the line, never its content; nothing logged | API: `AdminTests`, the format, size and line refusals |
| A-13 | E | The instance is used before an Admin has chosen its CPT content, schedule and AI settings | Until first-run setup is finished, everything but the account and administration answers `503` | API: `SetupTests` |
| A-14 | S, E | A web page open in the same browser uses an instance with development sign-in: by a request to `localhost`, or by pointing its own name at this computer (DNS rebinding) | With development sign-in, only requests addressed to `localhost`, an IP address or a configured name are answered, and none with another site's `Origin`; no cross-origin permission is ever given. With Entra, every request needs a token a page cannot obtain | API: `HostTests`, foreign hosts and origins refused on the API, MCP and the web app |

### Uploads and workers

| ID | Type | Threat | Mitigation | Test (planned) |
| --- | --- | --- | --- | --- |
| B-1 | D | Archive bomb, huge or malformed file | Nothing decompressed: other media types and any `Content-Encoding` refused with `415`; 100 MB, also for a body without a declared length; 50,000 claims; 10,000,000 segments and CSV rows of at most 4,096 characters, counted while streaming, over every 837 file in the upload together; one claim held at a time and no tree of levels ([limits](../bulk-and-edi.md#limits)); 10 jobs an hour per identity; for an 835, 10 files a job, 449 lines and 10,000 adjustments and remark codes a remittance claim, and 10,000 provider-level adjustments and 10,000 transactions a file, each file counting toward the hourly limit | `BulkReaderTests`: seeded fuzzing, each limit, a long CSV row with many fields; `UploadLimitTests`: a file at the limits read in flat memory; `JobApiTests`: `413`, `415` for other media types and compressed bodies, a body without a declared length stopped at 100 MB, `429` per identity; `RemittanceReaderTests`: seeded fuzzing of an 835, the line, adjustment, provider-level adjustment and transaction limits |
| B-2 | I | PHI kept beyond need | [Listed fields only](../adr/0009-upload-privacy.md), no ZIP code for a line not priced by location; expiry; **Delete job**; from an 835, only the [fields reconciliation uses](../adr/0009-upload-privacy.md#decision-outcome), never names, identifiers or references; **Delete reconciliation** | `JobApiTests`: **Delete job** removes inputs and results, expiry and cleanup; `BulkReaderTests`: a drug line keeps no ZIP code, and the patient and billing provider identifiers that link claims stay in memory and print as nothing; `JobApiTests`: no identifier in any stored row or log line after linked claims are priced (EDI-14); an 837I job's NPI, which found its CCN, in no result, claim or log line; stored columns against the list planned; `ReconciliationApiTests`: no patient name, payer claim number, provider, reference or NPI from an 835 in any stored row or log line, and **Delete reconciliation** removes its files and report |
| B-3 | I | PHI reaches a model or web search | `Bulk` cannot reference `Ai`; upload marks on every value of a claim opened from a job, which a date copied to a new line keeps; no free text on those screens | Architecture: dependency rule; AI (fakes): no synthetic claim value in any request; Browser: no text box; Web unit: `model.spec.ts` (a copied date keeps its mark) |
| B-4 | T | A spreadsheet formula in an export | Escaped | `BulkReaderTests`: each formula prefix, and a plain negative number left as it is; `JobApiTests`, `JobsTests`: the CSV download |
| B-5 | T | A stale worker overwrites results | Lease number checked in the same transaction; a reconciliation's lease also names its run, and 835 file numbers are never reused in a job | `JobLeaseTests`: a worker's publish after losing or outliving its lease, or after cancellation, refused; `ReconciliationApiTests`: a worker or file reader of a deleted reconciliation writes nothing into the next |
| B-6 | I | Admin or support staff read claims | Admins see counts and redacted reasons; `db-connect.sh` cannot read `job` | `JobApiTests`: job health without inputs, rejection redacted; Integration: role test |
| B-7 | I | Linked claims reveal a patient | The key stays in memory; only numbers within the job are stored | Bulk (C3): no key in stored rows or logs |
| B-8 | T, I | A retry makes a second job, or a reused key returns another upload's job | Idempotency keys per identity, compared with a keyed digest of the whole upload; a job becomes reviewable or queued in the transaction that records it under the key; each attempt holds the key by its own id, so one whose reservation lapsed can no longer release or complete it; a refused or interrupted upload releases its key | `JobApiTests`: a replay, a reuse with another file, a cut-off upload, a lost response, an identical upload while the first is read, a stalled upload finishing or cut off after a retry took its key; `CatalogApiTests`: a stalled load request finishing after a retry took its key |
| B-9 | I | An upload cut off part way leaves PHI behind | The half-read job is deleted at once; cleanup deletes any still reading after an hour | `JobApiTests`: cut-off upload, cleanup of an upload left reading |
| B-10 | I | Level I content from an upload outlives the CPT license | Removing CPT content deletes jobs with Level I codes or modifiers in their inputs or 835 service lines | `JobApiTests`: CPT removal |
| B-11 | I | A reverse proxy writes upload bodies to disk | The ingress streams request bodies ([open item 34](../open-items.md#decisions)) | Deployment (B12): ingress configuration |
| B-12 | I, E | An 835 reaches another owner's job, or matches claims beyond its job | Attached to one job of its owner only (`404` otherwise); claims match only within that job, by a control number one claim on each side has | `ReconciliationApiTests`: another owner's attach, report and delete answer `404`; claims and lines that could match more than one listed without a comparison |
| B-13 | T | A report reads as a finding that a payment was wrong, or as the contractor's rates | Statuses say _Potential_ and _Needs review_; every report carries a note that it supports a person's review; a publication cutoff is labeled as one; adjustment reason codes carry no X12 descriptions | `ReconciliationApiTests`: the note, the cutoff label, adjustments without descriptions |
| B-14 | T | A file's count is priced as what it is not: anesthesia minutes as a drug's units, or units as minutes | The file's own unit basis is kept through every edit; the job flags a mismatch and keeps the line out of pricing and the worksheet, and the engine refuses it too | `JobApiTests`, `AnesthesiaTests`: each mismatch unpriced, minutes priced; `JobsTests`: the worksheet |

Spoofing and repudiation: as the API.

### MCP

| ID | Type | Threat | Mitigation | Test (planned) |
| --- | --- | --- | --- | --- |
| M-1 | S | A token for another service is replayed | Audience and scope checked; no token passed on | MCP: wrong audience refused; a person's token without the scope, and a program's without the role, refused |
| M-2 | E | An agent spends money or acts as Admin | No admin, upload or job tools; a person confirms a paid lookup on our page, once, within 10 minutes | API: `WebLookupTests` (no tool argument confirms; only its person sees and confirms it; a second confirmation refused; an expired approval refused); Browser: `AiTests.A_person_approves_their_agents_lookup_on_its_page_and_no_one_else_can` (another account is told nothing is waiting; the owner approves once) |
| M-3 | T | CMS text instructs the calling agent | Prose returned in `sourceText` data fields; release names taken from link text only in each source's known shape, at most 80 plain characters | MCP: every text field checked; Ingestion: link text outside its shape is not a release |
| M-4 | E | An agent takes the person's MCP token to the REST API: administration, jobs, or confirming its own lookup | [REST refuses MCP tokens](../adr/0011-sign-in.md); confirming needs the web app's own token | API: an Admin's MCP token, and an MCP client's token carrying `app.access`, refused on every REST endpoint; CI check: Bicep sets that scope to administrator consent |

Information disclosure: CPT reaches MCP only with its own attestation (D-3). Denial of service: A-5.

### AI and web lookup

| ID | Type | Threat | Mitigation | Test (planned) |
| --- | --- | --- | --- | --- |
| F-1 | T, E | Instructions hidden in a question, document or page | Marked as data; outside text between the guardrail's document delimiters; read-only tools; Prompt Shields user prompt and document attack detection, set by `deploy.sh` and `ai-setup.sh` on every deployment they make, with a block or an attack annotation refused; an explanation from web pages keeps no address, amount or sentence about payment, links the pages it used and changes no price | API: `PromptInjectionTests` (an injected question and passage stay data, a blocked input and an annotated reply refused and never cached), `WebLookupTests` (instructions in a page never verify a rate); `scripts/test-ai-setup.sh` (no model is deployed without the guardrail), `deploy-checks.test.mjs`; against real models in P4 |
| F-2 | T | An invented price, source or reason | Amounts of the estimate written by Breaking B from the engine's steps or the result's records, never by the model; any other amount or percentage only where the sentence cites a source that gives it; why a line was or was not priced only from the engine's reasons, sent as citable records; codes only from the data sent, new ones from Breaking B's own search; citations checked against the IDs sent and the provenance index; addresses dropped | API: `QuestionTests` (fabricated amounts in any money form, IDs and addresses; an unpriced line answered from its reasons), `WebFindingsTests` (a finding's amount only beside the finding), `CodeExplanationTests` (amounts and addresses) |
| F-3 | I | SSRF: a page or redirect leads to an internal address | Public HTTPS on port 443 only; every resolved address must be public and the connection goes to a checked one; every redirect rechecked; size, time and robots.txt limits; network policy | API: `PageFetcherTests` (private, link-local, metadata, reserved and translated addresses, names resolving to any of them, redirects to them); network policy planned |
| F-4 | I | CPT, tokens or settings sent to a model | One egress gate with typed payloads that refuses by default | API: `AiGateTests`, `AiSearchTests`, `QuestionTests` (CPT-shaped text, upload marks, AI off); the other kinds planned |
| F-5 | D | Cost run up | A daily limit on AI requests, which also stops a web search whose pages a model would have to read, request slots for web lookups, token and tool-call caps, soft search thresholds, rate limits; at most three tries of a throttled call, each counted | API: `WebLookupTests` (batch limit, daily counter, lost reply keeps its reservation), `AiGateTests` (questions stop at the day's limit, two batches racing for the last slot, a reply after midnight settled on its own day, the threshold passed in flight stops the batch, throttled retries recorded) |
| F-6 | T | Poisoned shared cache: one user's bad finding shown to others | Only findings deterministic code verified on a CMS page, or prices verified on a page the provider's own price file index lists, are shared; a finding's quote must be on the page Breaking B fetched; keyed by code, date, place, setting and modifiers; they expire; stored and shared only where the publisher's recorded terms permit, others deleted after 24 hours | API: `WebLookupTests` (unverified and contractor findings stay with their user, a quote not on the page dropped, a changed page retires a finding); `PriceReferenceTests` (leads and links stay with their user). Residual: a site that names itself after a hospital in its own index can have its price verified and shared; the label names the provider, the source shows the site, the price is never in a total, and it expires (30 days by default) |
| F-7 | I | The cache reveals what someone searched | No phrase, ZIP code or upload value in a shared key or record; a finding names its owner only to limit who sees it | API: `WebLookupTests` (no ZIP code sent or stored, upload-marked lines refused) |
| F-9 | T, E | A model-written address is fetched, or a page's text decides what is fetched next | Candidate pages only from the search reply's metadata; the reply's text discarded; for a price reference, also each fetched host's `cms-hpt.txt` and one price file it lists for a fetched page; for source location search, only candidates on the official-host allowlist, proposed only for an Admin's approval; pages fetched only by `PageFetcher` | API: `WebLookupTests` (an address in the model's text never fetched); `PriceReferenceTests` (a search result not fetched never linked); `SourceLocationApiTests` (an off-allowlist candidate never fetched or shown) |
| F-10 | I | Level I content found on the web outlives the CPT license, or reaches a model, a user or a channel without permission | Every word the caller wrote that a lookup sends (code, modifiers, phrase, provider's name) is checked before it is sent; a finding whose code, description, quote or modifiers may hold Level I content is marked so when saved; it is searched for only while the web search attestation holds, reused, shown, confirmed or used to price only while it still holds and the channel serves Level I content (MCP with its own attestation); removing CPT content deletes such findings and every lookup approval, confirmed or not | API: `WebLookupTests` (synthetic Level I codes and modifiers: withheld without the attestation and per channel, also from questions that name them; deleted on removal), `PriceReferenceTests` (a synthetic code in a provider's name, through REST and MCP) |
| F-11 | T | A model reads a page's rate as being for the request when it is not (other modifiers, dates, state, setting or locality, another code's row, a year, a copayment, a charge, a self-pay price or the price of a pair), and the rate is labeled verified or used | Verified only when the amount's own row, its column's heading or the nearest heading above shows it as money, as a Medicare rate for one unit, and for the modifiers, setting, dates, state and locality asked for, and nothing there says otherwise; words elsewhere on the page count for nothing; one the page gives for something else can never be used; the record keeps the page's qualifiers, not the request's; a self-pay price never stands as a rate, and a rate of unknown kind is neither offered nor accepted as **Use this rate** | API: `WebFindingsTests` (each qualifier the page does not show, or shows only for another row, column or heading), `WebLookupTests` (page modifiers kept and refused on the line, an untyped rate refused, a self-pay price never stored as a rate) |
| F-12 | D | A fetched page or PDF is made to use up the memory or time of the process that reads it | Refused, not cut short, above 250,000 tags; or above 500 PDF pages, 300,000 drawing steps, 4 MiB unpacked in one page or 64 MiB in one document; one document read at a time. The PDF parser is a third-party library, so a flaw in it is still possible; the pod's memory limit is the last bound | API: `PageFetcherTests`, a page of nested tags and PDFs that unpack or repeat without end |
| F-13 | T, I | The Azure price list gives a wrong price, or learns something from being asked | The address is fixed, over HTTPS, without redirects, sign-in or cookies; only the region's short name is sent; the answer is limited in size and pages and only prices are read from it, for a cost shown to Admins | API: `ModelPriceTests` |
| F-8 | T | A proposal moves a dataset to another source, relaxes its terms, or changes a rule | A mapping proposal replaces only the files list, waits for an Admin and is tried first; a policy analysis is only kept for review | API: `MappingProposalTests`, `PolicyAnalysisTests` |

Repudiation: the ledger records every attempt.

### Ingestion

| ID | Type | Threat | Mitigation | Test |
| --- | --- | --- | --- | --- |
| I-1 | S | A file from an impostor host, a redirect off the allowlist, or one official site serving another's dataset | HTTPS, host allowlist at every hop, redirects on the host first asked (mapping packs excepted), a dataset's files and release pages only on its own site, recorded checksum | `AddressTests`, `DownloaderTests`: other hosts and redirects to them never requested, nor a redirect to another official host; `PipelineTests`: a file on another official site held, never fetched; `LabSourceTests`: a plain `http://` link is read over HTTPS only for the host of the HTTPS page listing it; `PipelineTests`: an approval of another checksum refused |
| I-2 | T | A changed or corrupt file gives wrong prices | Layout match, validation, published amounts recomputed where the file has the inputs, change bounds, hold, rollback | `MappedFileTests`, `PipelineTests`: each kind of bad file held while the old one serves; rollback; `FormulaCheckTests`: swapped anesthesia columns, and ambulance amounts in columns that do not apply; `YearlyValueSourceTests`: a document that states two values, or one its checks do not fit, held |
| I-3 | D, E | Archive bomb, huge file, endless transfer, or a file made to break a parser | Limits on download size and time, expanded size, and number of entries and cells, a Parquet file's cells and uncompressed size checked from its footer before any page is decompressed (the file's own statements; residual: a file from the official host that misstates them); archives and workbooks are never unpacked to disk, so their names are never paths; a data catalog (`data.cms.gov`'s, 18 MB on 2026-12-13) only as `application/json` and at most 64 MB, parsed once in memory and kept only as the releases it lists, as is the Federal Register's list of notices; a ZIP file inside an archive is read, one level deep, only when the file sought is not at the top, held in memory within one limit for all of them, its members counted with the rest; parsers in managed code, from official hosts only, under a role that can change only data | `DownloaderTests`, `MappedFileTests` (with nested archives), `LocationTests`: workbooks; `OppsSourceTests`: a Parquet file over the cell limit, one that expands past the size limit, a damaged one; `DocumentTests`: a damaged PDF; `DownloaderTests`, `ProviderTaxonomySourceTests`: a catalog of another type or malformed refused |
| I-4 | I | CPT stored without a license | An allowlist while parsing: without a license only rows with Level II codes and only loaded columns are kept; a row of neither kind refuses the file; descriptions and documents lose any passage not found free of it; layout reports show no values | `MappedFileTests`, `HcpcsTests`, `DocumentTests`: text of a Level I shape, built as the test runs, never reaches the archive, the database or a report |
| I-5 | D | Users queue loads to exhaust the system | Eligibility, rate limit, one writer, merged requests | `CatalogTests`, `LoadEligibilityTests`: what may be loaded, and requests merge; API: rate limits |
| I-6 | T | A bad mapping pack changes prices | Project releases only; checksum; data, not code; a fixed list of tables; pages only on the official hosts (`www.cms.gov`, `data.cms.gov` for the taxonomy crosswalk and Hospital Enrollments, `www.federalregister.gov` and `www.govinfo.gov` for the Part B deductible, `medicare.fcso.com` for First Coast's fees, and the Census Bureau's `www.census.gov` and `www2.census.gov`); validation; approval | `MappingPackTests`: altered, incompatible and invalid packs refused; `PipelineTests`: an edit to another site refused |
| I-7 | E | An approved release differs from the one reviewed | Approval names the exact release and checksum; decisions are carried out by `ingest`, which rechecks | `ApprovalTests`, `PipelineTests`: refused if the file, definition or checks changed after review; Admin: the same through the page |
| I-8 | T, D | An Admin supplies a file that is not CMS's, or one made to exhaust the instance | Admin and the web app's token only; only for a release held because its file could not be retrieved, never while its terms or license wait, and the terms page is read again before it is used; a file that may hold Level I content only while a CPT license holds, since it waits unfiltered; at most the largest size a source definition allows; the checks, validation and change bounds a download gets; provenance records it as imported, with the checksum taken at upload and checked again; audited; kept in the database only until ingestion reads it, where no role that reads for people sees it | `PipelineTests`: a web page refused, a ZIP file loaded with a download's checks and terms; API `AdminTests`: refusals and the size limit |
| I-9 | T, I | An Admin's edit to a source definition weakens its checks or lets Level I content through | An edit may change columns, landing pages and terms, never mark a file free of Level I content, nor add or change a field's constant, its part of the file name or a position in a file without column names, nor leave a table that prices use without a file on dates it has one for (only a project mapping pack can); pages only on the official site the dataset is published on, so a CMS dataset never moves to a contractor's site or the reverse; an edit waits for approval; a trial runs the layout and checks on a held release in staging and changes nothing; audited | `PipelineTests`: an edit that turns Level I filtering off, points to another site, a contractor's included, changes a constant, file-name part or position, or makes a pricing table's file optional, absent or missing refused; `SourceLocationTests`: a proposed location on another official site rejected; a trial reports missing columns; API `AdminTests`: the trial queued only for a held release with its file |
| I-10 | T, I | CMS's manuals are misread or reworded so that a modifier triggers the wrong payment rule or a code is taken as a preventive service without cost sharing, or the payment modifiers read from them are kept or shown without a license | Read only while CPT content is enabled, and only in the named sections; an Admin confirms every rule at once against the manual's words and page, or chose at setup to have each list confirmed in their name when it is first read, which ingestion can only add, never change, and audits: two letters or digits, one modifier unless the rule takes several, a warning when rules share one; pricing reads only confirmed modifiers, through a view that is empty while CPT content is off; a manual that differs from the confirmed list raises a notice that names no modifier, and the confirmed list keeps pricing; a confirmation made against lists read since is refused; a web page is at most 2 mebibytes, only its named part is read, as text, and its codes count only where it says the patient pays nothing; the audit log names the rules, never the modifiers; no people role reads them; removal deletes them | `DocumentTests` (read only with CPT content, once a version; the notice; a web page's part), `PaymentModifierReaderTests`, API `AdminTests` (hidden while off, refusals, audit, removal), `PricingDataTests`, `SchemaTests`; local tier: `PaymentModifierLicensedTests` |
| I-11 | E, T | A caller without load rights restarts a release an Admin is approving or retrying, such as through **Load all** of a year | A request joins any load, approval or retry already asked for and adds none; a new load is added only after the caller's load rights are checked, also for a release a stalled load left mid-pipeline | API: `CatalogApiTests` (`Caller_without_rights_joins_an_admins_work_and_adds_none`) |

Repudiation: every release event is kept.

### Database and licensed data

| ID | Type | Threat | Mitigation | Test |
| --- | --- | --- | --- | --- |
| D-1 | E | A compromised `api` changes prices | Its roles cannot write `release` or `ref`; a forged approval or mapping still meets `ingest`'s own validation, and is logged and reversible | `SchemaTests`: what each role may do; `ApprovalTests`: an approval overrules only the failures reviewed |
| D-2 | S, I | Traffic to the database is intercepted | Private network; full certificate and hostname checks | Integration: wrong name and certificate refused |
| D-3 | I | CPT served without permission | Permission per channel, held in memory, re-read within 10 seconds and at once on the instance that changed it, refused by default and when unknown; a license text changed in more than its copyright year, or a passed end date, withdraws it; removal deletes rows and originals and publishes a new bundle | API: `AdminTests` (lines refused per channel, withdrawal), `SourceTests` (archived originals), `WebLookupTests` (Level I findings, F-10); MCP: `McpTests`; Ingestion: `DrugAndZipTests` (removal) |
| D-4 | I | CPT or jobs return with a backup | Short retention; the restore runbook deletes both before serving | Gate review of the runbook; the P2 restore drill |
| D-5 | D | Connections run out | A connection budget per size preset | CI check: chart values within it |
| D-6 | T | A failed or doubled migration | [A transaction per script, and a lock](../adr/0007-migrations.md) | `MigratorTests`: two runners; a failing script |

Repudiation: A-3.

### Grafana and Prometheus

| ID | Type | Threat | Mitigation | Test (planned) |
| --- | --- | --- | --- | --- |
| G-1 | S, E | Sign-in by someone not meant to, or a default account; a flaw in Grafana used against the app | Entra only, through an application of Grafana's own with one role, Viewer, and assignment required: a Breaking B Admin has no access until given it, and nobody signs in as a Grafana Admin or Editor. An address of its own, so its pages share no origin with the app; built-in admin, password, anonymous sign-in, snapshots, public dashboards and the metrics page, which ignores sign-in, off; Grafana's content security policy on. Locally, Compose lets anyone at `127.0.0.1` view | CI check: `check-observability.mjs` on `grafana.ini`; chart check: its own host, required with Entra; P1: a Breaking B Admin without the role is refused, and `/metrics` and a dashboard refuse a request without sign-in |
| G-2 | I | Telemetry or dashboards reveal inputs, PHI or CPT content | Span and metric attributes from allowlists; framework request logs off below warnings; no generative AI content attributes; failed commands write exception types, never messages | API: `TelemetryTests`, marked inputs through every entry point that takes input in `api` (EP-01 to EP-08, EP-11, EP-17, including an Admin's CPT upload and a supplied release file) and the bulk job, and a CPT-shaped code through pricing, search, questions, MCP, CSV and EDI uploads and those Admin uploads; also an unhandled exception and a failed database command; none of them in logs, spans or metrics; ingestion: `TelemetryTests`, a failed check reported by type only |
| G-3 | T, S | A pod writes false metrics to Prometheus's OTLP receiver, to raise or hide alerts | The receiver is reachable only from this release's pods, never through the gateway; alerts on data read gauges `api` derives from the database; a notice keeps only an alert name, a dataset ID and a summary in the shape of Breaking B's rules | API: `AlertNoticesTests`; host test: network policy |
| G-4 | E, I | Prometheus's cluster read access is misused to run commands or read logs in pods | Cluster-wide, its service account may list and watch nodes and get `nodes/metrics` only, never `nodes/proxy`, which reaches every kubelet API; pods it may list and watch in the release's namespace only, and kube-state-metrics reads that namespace only, with a role there; it scrapes each kubelet's `/metrics/cadvisor` with the cluster certificate authority | Chart check: renderings; host test: role bindings and scrape (B12) |

Prometheus is not exposed. Tampering and denial of service: dashboards and rules are files, and Grafana or Prometheus can fail without affecting pricing; `api` then keeps open alerts open.

### Deployment and supply chain

| ID | Type | Threat | Mitigation | Test (planned) |
| --- | --- | --- | --- | --- |
| O-1 | T | A dependency, action or image is replaced | Actions pinned to commits and dependencies to lock files, base images to digests; images built from an exported snapshot and scanned before they are pushed; a bill of materials and build provenance attested for each image, verified before its digest is used; a keyless-signed chart that fixes the digest; release assets with checksums and an attestation | CI check: `check-workflows.mjs` (pins, permissions); `ci.yml` image scan; `release.yml` verifies the attestation (first run in Phase P) |
| O-2 | E | Excess Azure rights, or keys left on | Managed identities, narrow roles, key sign-in off | CI check: Bicep assertions; DS tests in Phase P |
| O-3 | D, T | Teardown deletes something else, or a script is altered | Live ownership marks and confirmation: a resource counts only while it carries the deployment's tag; an app registration only when its tags name this deployment and resource group, or name none and the record lists it; a budget only when its notifications name the deployment; a soft-deleted vault or Foundry resource only from this resource group. `deploy.sh` refuses to change an app registration or budget of its name that is another's. `ai-setup.sh` deletes a model deployment only while its creation time is the recorded one, and a Foundry resource only once it is empty. What cannot be read is never taken as gone: the run stops before deleting, or reports it and fails. Scripts pinned to a release, with checksums | Script: `scripts/test-deploy.sh`, a foreign resource survives and the group stays, an untagged recorded resource stays, another subscription's apps, another group's soft-deleted vault and another's budget stay, a wrong typed ID refuses, the purge needs its own confirmation (DS-21, DS-23, DS-24) |
| O-4 | I, E | Database tunnel misused | Entra, read-only role without `job` or webhook addresses, temporary network address, hostname checked | Integration: role test; Script: `scripts/test-deploy.sh`, the address is removed on failure and other addresses stay (DS-19, SEC-14) |
| O-5 | I, E | Local setup leaks a credential or grants too much, or the sign-in's token cache is read at rest | No keys in files; one model-calling role on one resource, for a runtime identity that is never the operator's own account; the token cache ([ADR 0029](../adr/0029-local-foundry-sign-in.md)) is a file only the app user can read, in a named volume, never logged; sign-out deletes it and `--remove` deletes the volume. A browser sign-in comes back to a port published on 127.0.0.1 only, by a container that exists only for the sign-in; its answer is useless without the secret and the state that container holds | Script: that port's address; files scanned; role asserted with a fake `az`; the operator's account refused; API: `AiConfigurationTests` (cache file mode, sign-out removes only the sign-in) and `LocalSignInTests` (a refused sign-in keeps nothing). Residual: the cache is unencrypted (accepted risks) |
| O-6 | T | A pod breaks out, or a foreign image runs | Restricted pod security, non-root, network policies; the relay pod for the tunnel runs the API's own image with no service account token and stops within 8 hours | CI check: `check-host-config.sh` on every chart rendering; host test: a namespace enforcing Restricted admits every pod, hooks included |
| O-7 | I | A secret, PHI or CPT is committed | Hooks, guards and scans on every push | CI check |
| O-8 | S | A fork or branch deploys through GitHub | The deploy workflow runs by hand only, in the `azure` environment with required reviewers; the federated credential trusts only that environment's subject. Whoever may approve a run there, or change what it runs on `main`, acts with the identity's standing rights: Owner on the resource group, app registrations and Directory Readers | CI check: `check-workflows.mjs` (a job that signs in to Azure runs in an environment) |
| O-9 | E | The namespace role the database tunnel needs is used to run a pod as any service account there, `migrate`'s included, and so act as the database administrator | Only the person deploying gets it, never a service principal such as a pipeline's identity, recorded with the deployment ID and removed by teardown; others need an operator to grant it; documented as full control of the database, for operators only, since no narrower built-in role allows port-forwarding (open items) | Script: `scripts/test-deploy.sh` checks the assignment's scope and description |
| O-10 | T | Flux installs a chart or settings an attacker changed | Flux reads `deploy/flux` at the commit the release's `deploy.sh` names, which a rerun of that release keeps, a checkout's too (another release uses the tag), and the chart from the registry by the digest it names (by version otherwise), verified with a keyless signature whose identity must be the publishing repository's release workflow at `main`, from which alone publishing runs; the release's `deploy.sh` names that repository, and Bicep builds the chart address and the identity from it; values come from Bicep's substitutions only | CI check: `check-flux.mjs` (variables match Bicep; the release renders), `check-workflows.mjs` (the signature subject, resolved from Bicep, and the publishing jobs' ref agree); Script: `scripts/test-deploy.sh` (the bundled script passes the stamped commit, chart digest and repository; another release passes no commit and no chart digest). Residual: a release first installed by a checkout's `deploy.sh` has its chart taken by version, and the tag read, which only someone allowed past the release tag ruleset can move ([GitHub settings](../development.md#github-settings-for-releases)) |
| O-11 | S, I | The gateway's certificate key is read or replaced | Key Vault with Azure roles only: the gateway's identity may read it, the person deploying may import it; the record and the certificate are checked in the summary | CI check: `check-azure-settings.mjs`; DS tests in Phase P |
| O-12 | T, E | The host test changes the maintainer's machine, cluster or stack | A temporary worktree, its own Compose project with no published ports, a `kind` cluster with a temporary kubeconfig, everything removed afterwards; every rendering passes `check-host-config.sh` first | Script review at F1; the render step fails on any published port |
| O-13 | S | Teardown leaves the gateway's record in the operator's DNS zone, pointing at a public address Azure may give to someone else, who then serves pages under the deployment's name | `teardown.sh` removes the gateway's public addresses from the A records `deploy.sh` marked with the deployment ID and from those of the recorded host names, in the zone in use and every zone given up since, stops before deleting anything when those addresses or the zone in use cannot be read, reports an earlier zone it cannot read, names the hosts whose records are at another DNS provider, keeps a record that now holds another address and names it at the end when `deploy.sh` wrote it, reports one it can no longer tell apart once the cluster is gone, and counts what is left in its recheck. Nothing in the cluster can write to the zone: `deploy.sh` does, with the operator's access, and leaves a record it did not write. After a change of zone or name it asks the operator to delete the old record | Script: `scripts/test-deploy.sh` (records written, another's kept, the gateway's address removed, also for a name or zone given up, a repointed record kept). Residual: records at another DNS provider are the operator's to delete |
| O-14 | T | A release workflow run publishes a commit that is not on `main` or did not pass CI and the host test, or replaces a published image | Publishing stops unless the released commit is on `main`, compared with `main`'s SHA, and every job of the `ci.yml` run of its push to `main` passed, the host test included, checked by the workflow's own revision before it checks out that commit by SHA; an existing image is reused only when this workflow at `main` attested it and its revision label names the same commit, and a chart is signed again only when that workflow attested it and it pins the release's image, never overwritten; a version the run cannot verify stops it | Script: `scripts/build/test-release.sh` (a commit off `main`; a failed, cancelled, skipped or missing host test; a failed build; an unattested image or chart, another commit's image, a chart pinning another image, an unreachable registry); CI check: `check-workflows.mjs` (the gates run before the released commit is checked out) |

Repudiation: Azure's activity log.

### Webhooks

| ID | Type | Threat | Mitigation | Test (planned) |
| --- | --- | --- | --- | --- |
| N-1 | I | A webhook address points inside the network | Admin only; HTTPS on port 443, no user name, no Internet Protocol version 6 (IPv6) literal; the address connected to must be public, checked after name resolution; no redirects or proxy | API: `AdminTests`, internal and malformed addresses refused, and the public-address check |
| N-2 | I | An address that embeds a secret leaks | Shown, audited and logged by its host only; never exported; unreadable by the people-reading role | API: `AdminTests`, audit and export; `SchemaTests` |
| N-3 | I | A payload carries sensitive data | Fixed fields: type, kind, dataset, the notice's text, time, link; an alert's text is its rule's summary and name | Ingestion: `NoticeTests`; API: `AlertNoticesTests` |

## Accepted risks

| Risk | Why accepted |
| --- | --- |
| A compromised `api` can return false results, or approve a wrong release that passes validation | It serves every answer; signing its decisions would not help, since it would hold the key |
| `deploy.sh` never removes access, so an Admin, User or reader left out of a later run keeps it | It cannot tell an outdated grant from one made in the Entra admin center; its plan and summary say so, and [the Azure guide](../deployment/azure.md#run-it-again-or-change-settings) gives the removal steps. Disabling a person's Entra account ends their sign-in and database access |
| Each person who ran `deploy.sh` keeps what that run gave them, after someone else takes over: the namespace role, which is full control of the database (O-9), Key Vault Certificates Officer and Grafana's Viewer | `deploy.sh` cannot tell a successor from a second operator; [the Azure guide](../deployment/azure.md#run-it-again-or-change-settings) gives the removal steps, and teardown removes them all |
| The Key Vault, which holds the certificate and its private key, the storage account and the Foundry resource have public addresses | They answer only an Entra identity with a role on them; no account key works. Private endpoints would add cost and a network path for the person who imports the certificate. Only the database is on a private network alone |
| KEDA signs in to PostgreSQL with its token over a connection that checks no certificate (`sslmode=require`), so an attacker inside the virtual network could take the token | KEDA documents `require` with workload identity; the token is for Azure Database for PostgreSQL only, and its role, `queue_reader`, reads two counts, whether search by meaning is due, and nothing else; the server is reached privately. `verify-full` is to be tried in P1 (open item 46) |
| The `Server-Timing` header tells a caller how long the server took | Only a duration, which a caller can measure anyway; it lets load tests judge the server alone (SCL-10) |
| An operator with database access can read CPT content | The operator runs the instance and its license covers it; `db-connect.sh` documents it |
| Dates, ZIP codes (the patient's own, for equipment) and control numbers kept for up to the retention period can identify a patient | Needed for retries and matching; short-lived and isolated |
| A user can retype claim details into an ordinary worksheet or question | Cannot be detected; the interface says not to |
| A mapping pack's checksum comes from the same place as the pack | Validation and approval are the defense ([ADR 0015](../adr/0015-supply-chain.md)) |
| A CMS file can change meaning but not layout | Change bounds and quick rollback; not provable |
| The cluster does not refuse unattested images | Only a preview exists ([ADR 0015](../adr/0015-supply-chain.md)) |
| Web lookup data may leave Azure's compliance boundary | Off until an Admin turns AI on, disclosed there, and approved each time |
| A request in flight can pass a spending threshold | Disclosed as soft (AI-08) |
| A local instance's Foundry token cache is unencrypted in its volume, so anyone who can read the volume, a host administrator included, can call Foundry as the runtime identity | Containers have no keyring ([ADR 0029](../adr/0029-local-foundry-sign-in.md)); the identity holds only Foundry User on one resource; docs say so |
| Request counters are lost if the database crashes, so a caller gets a fresh limit | Unlogged for write speed; a minute's window refills soon anyway |

ADR is an architecture decision record.

## Outside this model

A malicious Admin, Azure owner or maintainer; a compromised Microsoft, GitHub or CMS; the user's own device; physical access. The development environment has [its own records](../development.md#no-bash-sandbox-in-the-container). Breaking B makes no claim of compliance with the Health Insurance Portability and Accountability Act.

## Related

- [Security and licensing architecture](../specification/security.md)
- [Testing strategy](../specification/testing.md)
- [ADR index](../adr/README.md)
