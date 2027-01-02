# Functional requirements

What Breaking B does: 209 requirements with their acceptance criteria. Quality, security and delivery requirements are in [Non-functional requirements](non-functional-requirements.md).

## Contents

- [How to read this](#how-to-read-this)
- [Product objectives](#product-objectives)
- [Payment systems](#payment-systems)
- [Adjustments and charge review](#adjustments-and-charge-review)
- [Code sets and reference data](#code-sets-and-reference-data)
- [Ingestion](#ingestion)
- [Pricing engine](#pricing-engine)
- [Explanations](#explanations)
- [User interface](#user-interface)
- [Administration](#administration)
- [Bulk pricing and EDI](#bulk-pricing-and-edi)
- [API and MCP](#api-and-mcp)
- [AI](#ai)
- [Identity and access](#identity-and-access)
- [Related](#related)

## How to read this

Identifiers are stable and come from [Spec 2](../../specs/02-application/spec.md), whose text governs: a row here is a summary. Where the spec lists tests for a requirement, every one of them is an acceptance criterion too. Milestones, code, tests and documents are in [Traceability](traceability.md).

Abbreviations: alternative payment model (APM), application programming interface (API), architecture decision record (ADR), artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), CMS Certification Number (CCN), Code of Federal Regulations (CFR), comma-separated values (CSV), continuous integration (CI), core-based statistical area (CBSA), Current Procedural Terminology (CPT), electronic data interchange (EDI), Health Professional Shortage Area (HPSA), Healthcare Common Procedure Coding System (HCPCS), Hypertext Transfer Protocol Secure (HTTPS), JavaScript Object Notation (JSON), Kubernetes Event-driven Autoscaling (KEDA), Merit-based Incentive Payment System (MIPS), Model Context Protocol (MCP), protected health information (PHI), Representational State Transfer (REST), Uniform Resource Locator (URL), user interface (UI).

## Product objectives

Full text: [Spec 2, section 1](../../specs/02-application/spec.md#1-product-objectives).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| OBJ-01 | Retrieve, validate, version and publish CMS pricing data automatically | A fresh instance loads every public R1 dataset with no manual step, and a new release publishes or is held |
| OBJ-02 | Reproducible estimates for any date of service | The same request and bundle give byte-identical results; two dates use their own releases |
| OBJ-03 | Payment systems identified automatically | No request or screen requires choosing a fee schedule |
| OBJ-04 | Payment rules, including interactions, applied deterministically | Rule interaction tests give the same result in any input order the rules treat as equal |
| OBJ-05 | Every calculation explained and auditable | Every available amount has a trace that recomputes to it |
| OBJ-06 | AI never calculates, decides eligibility or is an authoritative source | No AI output can reach an amount field; the engine references no AI code |
| OBJ-07 | Serves billers, developers, percent-of-Medicare businesses and AI agents | The stories for each audience in the user stories pass |
| OBJ-08 | Free, easy to try and deploy, accessible | Local start and one-command deployment work from their documents alone |

## Payment systems

Full text: [Spec 2, section 4](../../specs/02-application/spec.md#4-payment-systems).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| PS-01 | Record any omitted Part B payment system and whether to add it | An ADR lists the systems considered and the decision |
| PS-02 | Published amounts, estimates and adjudicated payments kept distinct | Every amount carries its type; no text calls an estimate a payment made |
| PS-03 | Contractor-priced codes priced only from a contractor schedule or a supplied rate | Without either, the line is unpriced with its reason; an individually priced service stays unpriced |
| PS-04 | Mutually exclusive settings side by side, never summed | No total spans facility and non-facility, or professional and facility payments |
| PS-05 | Rules needing unpublished context reported as needing claim information | Each listed rule yields its EXP-08 reason and never a guessed amount |
| PS-06 | Hospital search by name; CCN sets the wage index | A reclassified hospital uses its own index; a ZIP fallback is labeled; outliers are flagged, not calculated |
| PS-07 | CMS pricers evaluated as validation references only | No pricer code is in the product; tests that use one cite it |
| PS-08 | Payment status indicators use CMS's values, meanings and dates | A no-payment status shows its source and effect and never an invented amount |
| PS-09 | Contractor fee schedules ingested like any release | One contractor's rates price only their jurisdiction, locality and dates, and results name it |
| PS-10 | CMS reference amounts for services Medicare does not pay | Spec tests: labels, published and calculated values, the two unavailable texts, never in totals |
| PS-11 | Provider-published price references | Spec tests: verified, unverified lead and link only; never in totals; not for upload-derived lines |

## Adjustments and charge review

Full text: [Spec 2, section 5](../../specs/02-application/spec.md#5-part-b-adjustments-and-cost-sharing).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| ADJ-01 | Provider type adjustment, effective-dated | Asked only where the payment system uses it; the percentage and its source are in the trace |
| ADJ-02 | Participation and limiting charge | Participating is a labeled default; a non-assigned claim shows liability up to the limiting charge |
| ADJ-03 | HPSA bonus shown separately as a quarterly payment | Listed ZIP, undetermined and claimed-by-modifier outcomes each shown |
| ADJ-04 | Optional user-entered MIPS percentage | Applied only when entered and labeled user-provided |
| ADJ-05 | Sequestration on Medicare's portion only | Patient responsibility is equal with and without it |
| ADJ-06 | Deductible and coinsurance rules per payment system, as data | Laboratory, preventive and outpatient rules, and the exemptions in 42 CFR 410.160(b), come from loaded parameters, not code; which codes are preventive comes from CMS's pages ([ADR 0052](../adr/0052-preventive-services.md)) |
| ADJ-07 | Deductible status, scenarios and drawdown across lines | Spec tests: partly met, exempt lines, two years, each scenario, the "For priced lines only" label; an excess balance is rejected. Reordering lines with one coinsurance rate and no cap leaves totals unchanged apart from rounding; with mixed rates, totals follow the labeled order |
| ADJ-08 | Breakdown in the verified order for each payment system | The trace order matches the payment-system document, with its CMS source |
| ADJ-09 | Lesser-of rules with an optional submitted charge | A lower charge caps the allowed amount in the trace; with none, the assumption is labeled |
| ADJ-10 | Qualifying APM participant status from 2026 | Spec tests: both estimates when unknown, each with its own deductible scenarios, both file shapes, a 2025 date with one factor |
| CHG-01 | Charge review with a status for each charged line | Every status reachable; the difference is signed; never underpaid or overpaid |
| CHG-02 | A missing charge never stops pricing; a zero charge is flagged | A missing charge prices with its label; zero is never priced as $0 by default |
| CHG-03 | The same charge fields and statuses in every channel | Worksheet, REST, MCP and export return equal values for one request |

## Code sets and reference data

Full text: [Spec 2, section 6](../../specs/02-application/spec.md#6-code-sets-and-reference-data).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| CODE-01 | HCPCS codes from CMS's quarterly Level II file | The current file loads with both description types, dates and indicators |
| CODE-02 | Level I content only from the licensed sources | Synthetic Level I-shaped rows in a Level II file are dropped and reported |
| CODE-03 | The HCPCS file parsed from its published layout by a declarative mapping | A layout fixture parses; a layout mismatch holds the release |
| CODE-04 | Codes validated on the date of service | A code is refused before its add date and after its end date, with the versions recorded |
| CODE-05 | Descriptions stored separately and all searchable | One result per code whichever description matched, by words or by meaning; none is overwritten; Level I descriptions are embedded only while AI use of CPT covers Foundry |
| CODE-06 | Coverage indicator shown as general information | Quoted label with source and date; absent from search; changes no amount |
| CODE-07 | A code's own coding edits shown on the worksheet line | MUE and add-on facts by setting and date with release and row, or why none; no PTP list; absent from search; Level I only with CPT content; changes no amount |
| CPT-01 | None mode is the default | A new instance serves no Level I content in any channel |
| CPT-02 | Download mode takes codes and descriptions from CMS pricing files | After acceptance, covered files load with Level I rows, and every code the physician and laboratory schedules price has a description |
| CPT-03 | Upload mode adds licensed descriptions | Uploads add and never replace descriptions; a passing year never disables one; the date of service chooses among several editions; unknown codes show "not priced by Medicare" |
| CPT-04 | Licensed modes need recorded attestations | Neither mode enables with a box unticked; who, when and the text version are stored; changed text asks again |
| CPT-05 | AI use of CPT is separate and off, per destination | Each destination is refused without its own line; on, only the attested ones receive content |
| CPT-06 | One action removes CPT content and everything derived | No Level I row, embedding, cache entry or original remains; checksums do |
| CPT-07 | CPT content kept out of logs, telemetry, fixtures, images and the repository | Log scans and the guard find none after synthetic Level I activity |
| CPT-08 | The Stark law code list is never a source | No source definition names it |
| CPT-09 | Without a license, retrieve and store only what terms permit | Level I rows never stored; only filtered archives kept; checks report `partially_checked` |
| CPT-10 | Permissions fail closed, per channel | Revocation, an ended license or changed text stops serving, jobs and AI use at once |
| CPT-11 | Dental content only under an Admin's ADA confirmation | Without it, no dental row is loaded, shown or served and a dental line is refused; withdrawal removes them |
| CPT-12 | A contractor's terms accepted as the license for its Level I rows | Rows load only with the terms and the AMA license accepted; withdrawal removes them |
| MOD-01 | Date-effective modifier catalog | A modifier outside its dates is invalid |
| MOD-02 | Searchable, ordered, multi-select modifier control | Usable by keyboard; recommendations never hide valid options |
| MOD-03 | One ordered modifier list per line, validated the same everywhere | An invalid combination is flagged with no amount in every channel and never dropped |
| GEO-01 | ZIP to locality files with CMS's versioning | A past-year date uses that year's end-of-year file; a split ZIP needs +4 |
| GEO-02 | Equipment, ambulance and HPSA ZIP files | Each designation is found for a ZIP and date |
| GEO-03 | Wage index and crosswalk data | A CCN and a CBSA resolve to an index for a date |
| GEO-04 | ZIP not found is diagnosed, never substituted silently | Format, missing and split cases differ; a nearby ZIP needs confirmation and labels the result |
| GLOS-01 | Curated, cited glossary file | Schema check: every term has a definition and a CMS source |
| GLOS-02 | Glossary in the API, MCP and a page | The three return the same entries |
| GLOS-03 | Accessible glossary popovers | Tap, click and focus each open one; nothing is hover-only |
| DOC-01 | CMS document index with provenance | Each listed document has a URL, date, version, checksum and chunks |
| DOC-02 | Documents and chunks classified for Level I content | Unknown counts as containing; excluded chunks never reach an AI request |

## Ingestion

Full text: [Spec 2, section 7](../../specs/02-application/spec.md#7-cms-data-ingestion).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| ING-01 | Discover releases and corrections without assuming stable names | A renamed file on a recorded page is found |
| ING-02 | Allowlisted HTTPS downloads with full provenance | Another host is refused; a duplicate is detected by checksum |
| ING-03 | The formats CMS uses | A fixture of each format found loads |
| ING-04 | Declarative mappings that keep source positions | Every loaded record names its file and row |
| ING-05 | Validation; blank, zero and not applicable kept distinct | Per-layout tests; a blank never becomes zero |
| ING-06 | Release lifecycle with atomic publication and rollback | A failure at each stage leaves the last release serving; reprocessing changes nothing twice |
| ING-07 | Schedule, publish policy and notifications | Each setting changes behavior; mapping edits always need approval |
| ING-08 | First run loads public datasets | The application prices each system as its data arrives; CPT-bearing data waits |
| ING-09 | Polite downloading | Requests are spaced, identify the project and honor caching headers |
| ING-10 | CronJob and Job entry points with one writer per dataset | A second writer for a dataset waits or exits |
| ING-11 | Versioned source definitions found from landing pages | Discovery uses no stored file URL |
| ING-12 | Name-based mappings with aliases | Reordered and aliased columns load unchanged |
| ING-13 | Auto-publish only on proven equivalence | A new column holds; an out-of-bounds change is reported with a severity |
| ING-14 | Unexpected releases held with a layout diff | Serving continues; the notice names the failed checks and shows no Level I content |
| ING-15 | Mapping packs applied without redeploying | A verified pack publishes a held release after approval; a bad checksum is refused |
| ING-16 | Optional Foundry mapping proposal | See AI-05 and AI-15 |
| ING-17 | Manual mapping and landing-page edits | An edit validates against staging; an off-allowlist page is refused |
| ING-18 | Every adaptation recorded | Source, approver and validation result are stored |
| ING-19 | Immutable releases, pricing bundles and publication cutoffs | Spec tests: replay, a late-loaded correction, an undated release, a cutoff before the first release |
| ING-20 | Terms recorded for every artifact | Unverified or changed terms hold the release and block retrieval |
| ING-21 | License-page links, download recovery and import queue | Spec tests: unsafe derived links, changed terms, matching terms, retries, imported provenance |
| ING-22 | Current and upcoming year coverage window | Spec tests: two years, a correction, a same-URL replacement, a mid-quarter date |
| ING-23 | Data catalog and on-demand loading | Spec tests: each status and eligibility outcome, permissions, shared jobs, partial success |

## Pricing engine

Full text: [Spec 2, section 8](../../specs/02-application/spec.md#8-pricing-engine).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| ENG-01 | Standalone engine library | The architecture test finds no infrastructure reference |
| ENG-02 | Deterministic and versioned | Property test: repeated pricing is identical |
| ENG-03 | Strategies with explicit rule precedence | Interaction tests follow the recorded precedence |
| ENG-04 | Decimal arithmetic, rounding only where CMS says | No floating point in the engine; every rounding is a trace step |
| ENG-05 | Every applicable payment system priced side by side | A code in two systems returns both |
| ENG-06 | Required-inputs resolver | UI, REST and MCP return the same inputs and reasons |
| ENG-07 | Missing inputs explicit, allowed defaults labeled | Each missing input gives a label or incomplete, never a guess |
| ENG-08 | In-memory snapshots, no queries per request | A request priced from the active bundle issues no query for prices; a publish swaps atomically; exceptions are listed in an ADR |
| ENG-09 | Encounter pricing, linked lines and totals | All spec tests for this requirement |
| ENG-10 | Coding edits as findings | Each family by date and setting; units combine only as the adjudication indicator says; add-on types 2 and 3 can be indeterminate |
| ENG-11 | Data gaps withhold only what depends on them | All spec tests for this requirement |
| ENG-12 | Opt-in estimate as of a reference date | All spec tests for this requirement |
| ENG-13 | Opt-in supplied rate per line | All spec tests for this requirement |
| ENG-14 | Files still loading are never presented as a missing price | All spec tests for this requirement |

## Explanations

Full text: [Spec 2, section 9](../../specs/02-application/spec.md#9-explanations).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| EXP-01 | Step-by-step math with real numbers | Substituted values recompute to each step's result |
| EXP-02 | Each adjustment is a line with its policy reference | No adjustment step lacks a source |
| EXP-03 | Source citations, file rows and archived copies | Every value resolves to a file and row; download permission is checked at download |
| EXP-04 | Factor terms open glossary popovers | Every factor in a trace has an entry |
| EXP-05 | The same trace everywhere; Copy calculation | API, MCP and export traces match; the copy omits claim identifiers |
| EXP-06 | Warnings, assumptions and limitations listed | Every labeled default and limit appears in the result |
| EXP-07 | Historical comparison and date range | Two dates show difference and cause; a range breaks at gaps |
| EXP-08 | Check completeness with reason codes | Each status and reason is reachable and equal in every channel |
| EXP-09 | The source of every value shown | Code, description and amount each carry their own source |
| EXP-10 | Math and evidence linked both ways | Spec tests: mouse, keyboard, touch, announced source |

## User interface

Full text: [Spec 2, section 10](../../specs/02-application/spec.md#10-user-interface).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| UI-00 | Wireframes and flows for every screen, and the visual direction | Every screen has phone and desktop wireframes and a flow |
| SRCH-01 | One search box | Codes, descriptions, abbreviations and everyday terms all find the expected code |
| SRCH-02 | Ranked results as the user types, from loaded data | Local results first; codes that have the words never wait for AI, and close matches follow under their own heading; a load is offered before any web lookup |
| SRCH-03 | Hybrid matching | Exact, full-text, fuzzy and semantic cases each rank as expected |
| SRCH-04 | Searches only what is loaded and permitted | No Level I result without a license |
| SRCH-05 | Search works without AI | With the fake client failing, results still return |
| SRCH-06 | No fee schedule choice first | Search takes no payment-system input |
| DESC-01 | One primary description | The same one in search, worksheet and results |
| DESC-02 | No duplicate descriptions | Normalized equals and truncations collapse |
| DESC-03 | Why it matched | A non-primary match shows one highlighted line |
| DESC-04 | Other descriptions on request | Collapsed by default; a preferred type persists in the browser |
| DESC-05 | Descriptions outside the UI | API and MCP return the primary and a distinct list; CSV the primary; the control exposes `aria-expanded` |
| WS-01 | Inputs, with location only where it matters | National, required and uniform cases each behave as recorded per system |
| WS-02 | Fields appear only when needed | Fields equal the resolver's list, each with its reason |
| WS-03 | Worksheet settings with line overrides | A line override wins; an unknown setting shows both rates |
| WS-04 | Add, remove, duplicate and edit lines | A code change clears inputs that no longer apply |
| WS-05 | CSV import, Paste rows and the upload mark | Unrecognized columns never leave the browser; added rows count as typed; the marks of a claim opened from a job survive edits and limit Ask |
| WS-06 | Fields announced as they appear | A live region announces each |
| WS-07 | Edits, pricing and draft recovery | All spec tests for this requirement |
| WS-08 | Medicare's rate on each line as it is typed | It is the amount the estimate then uses; what is missing is said as what to do |
| WS-09 | One main button and the claim's total in a panel that stays in view | One total for each claim, the facility's and the clinician's apart, where its lines' amounts can be added, in the panel and at the top of the estimate; it says what to do when it cannot price; focus is never under it |
| WS-10 | An open page notices newer data without a reload | All spec tests for this requirement |
| RES-01 | Complete side-by-side results | Every listed element renders when present |
| RES-02 | Step-by-step math with popovers | Math opens in one action |
| RES-03 | Ask about this price on each result | Chips work; upload-derived estimates offer no free text |
| RES-04 | Result labels, unpriced results and reason codes | All spec tests for this requirement |
| RES-05 | The estimate note on every result | The exact text in every channel |
| RES-06 | Result layout and grouping | Amounts and attention first; API and MCP return the six groups |

## Administration

Full text: [Spec 2, section 11](../../specs/02-application/spec.md#11-administration).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| ADM-01 | Validated, audited settings with JSON export and import | A round trip is lossless; invalid values are refused; each change is audited |
| ADM-02 | CPT content page | Every mode and attestation is reachable |
| ADM-03 | Update schedule, coverage window and user loads | Each takes effect on the next check or request |
| ADM-04 | Dataset release actions | Approve, reject and roll back work and are audited |
| ADM-05 | Mapping change review | A held release can be fixed by each path |
| ADM-06 | Status page | Shows every listed item, with gaps in pricing dates |
| ADM-07 | Read-only roles view | Lists assignments from a fake Graph; no write call exists |
| ADM-08 | Audit log | Every admin action has an actor and time |
| ADM-09 | Bulk retention, 24 hours by default | Expired jobs are deleted on time |
| ADM-10 | First-run setup | Until completed, only the wizard is served |
| ADM-11 | AI usage limits | Finite defaults; one set binds web, REST and MCP; upgrades keep saved values |

## Bulk pricing and EDI

Full text: [Spec 2, section 12](../../specs/02-application/spec.md#12-bulk-pricing-and-edi).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| BULK-01 | One job pipeline with explicit states | Only listed transitions occur; inputs freeze when queued |
| BULK-02 | Streaming, claim by claim | A malformed claim is reported by position and the rest complete |
| BULK-03 | Size, count and rate limits | Each limit refuses with its reason |
| BULK-04 | PostgreSQL queue with KEDA scaling | Workers scale from and to zero |
| BULK-05 | PHI handling | Raw bytes never stored; Delete job hides the job at once and removes all of it within minutes; downloads delete nothing; logs hold no upload value |
| BULK-06 | Users see only their own jobs | Another user's job returns not found |
| BULK-07 | CSV formula injection escaped | Each trigger character is neutralized |
| BULK-08 | Upload data never reaches AI or web lookup, except a code and its loaded description for **Explain in plain language** | No free-text box; requests carry only the chosen question; an explanation request carries only the two fields |
| BULK-09 | Batch access | One application identity cannot read another's job; Admins see health only; MCP has no batch tool |
| BULK-10 | Job reliability | Spec tests: lost lease, late publish, killed final attempt, retry limit, duplicates |
| BULK-11 | Results at any size | Summary, filtered paged table and each download agree |
| EDI-01 | 837P import | Fields extracted; Price all lists flagged claims first |
| EDI-02 | 837I outpatient import | Bill types 13x and 85x only; others refused; the CCN is suggested and confirmed for 13x |
| EDI-03 | Imported claims priced and charges reviewed | No claim is called underpaid or overpaid |
| EDI-04 | Permitted sources only | Every rule used cites a source read; ambiguity is reported |
| EDI-05 | Fictional synthetic fixtures | Invalid identifiers, labeled, Level II only |
| EDI-06 | In-house streaming parser | Delimiter variations parse; no X12 package is referenced |
| EDI-07 | Two-level validation | Each structural failure rejects the file; each claim failure skips or flags as specified |
| EDI-08 | Out of scope and compatibility stated | The document carries both statements |
| EDI-09 | Public references cited | The document cites them and no implementation guide |
| EDI-10 | Hardening | Fuzzing finds no crash; limits come from measured streaming |
| EDI-11 | Narrow fixtures | One per listed variation |
| EDI-12 | Field resolution rules | One cited fixture per rule |
| EDI-13 | Provenance table for the importer | Gate review matches it to the code |
| EDI-14 | Rules that span claims in a file | Spec tests: summed, different patients, ambiguous, key never stored |
| RCN-01 | 835 added with the claim files it answers, or attached to a job | Both routes produce a report; several claim files give one |
| RCN-02 | Like-with-like comparison | Each status, denied included; provider-level adjustments separate |
| RCN-03 | Adjustment codes as reported | No X12 description ships |
| RCN-04 | 835 parsing and PHI | Same validation, hardening and retention tests as 837 |
| RCN-05 | Report output: totals of what matches, was paid less or more and was denied; most money to check first | Spec tests for this requirement; counts add up; absent from MCP |

## API and MCP

Full text: [Spec 2, section 13](../../specs/02-application/spec.md#13-api-and-mcp-server).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| API-01 | Versioned REST API | Every listed capability is in the OpenAPI document |
| API-02 | Level II examples executed in CI | Every endpoint has one that passes |
| API-03 | Rate limits, errors, idempotency and caching | All spec tests for this requirement |
| API-04 | Batch job results | 202, progress, paging and streams; links die with the job |
| API-05 | Compatibility and versions | CI fails on a breaking change |
| MCP-01 | MCP tools over the same services | Spec tests for lookup approval; the line cap refuses larger requests |
| MCP-02 | Structured results; CMS text delimited | Injected instructions stay in data fields |
| MCP-03 | Two sign-in modes, no secrets | Metadata and challenge tests pass; no admin tool exists |
| MCP-04 | README section for MCP | Generated from the tool schemas |
| MCP-05 | MCP document | Every tool has an executed example |
| MCP-06 | AI assistants page | The commands hold this instance's address and client ID, and the real client lists the tools with them |

## AI

Full text: [Spec 2, section 14](../../specs/02-application/spec.md#14-ai-with-microsoft-foundry).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| AI-01 | Ask about this price | Answers cite or decline; a new number comes from the engine, a code from the code search; general questions need no AI; the web gets the question only |
| AI-02 | Semantic search | Only permitted content is embedded; an Admin sees how far it is, or why it stopped |
| AI-03 | Grounding in CMS documents | Citations resolve to the local index |
| AI-04 | Optional, approved, paid web lookup | All spec tests for this requirement |
| AI-05 | Mapping proposals | Schema-valid, staged and approved, or never applied |
| AI-06 | Policy change analysis for review | Output is a proposal only |
| AI-07 | Citations validated; model URLs have no authority | A model-written URL is never shown or fetched |
| AI-08 | Safeguards, usage limits and ledger | All ledger tests in the spec; evaluation sets exist |
| AI-09 | Built on fakes and recorded responses | The suite passes with no network |
| AI-10 | Local Foundry setup script | Fake-CLI tests: confirms first, writes no keys, removes only its own |
| AI-11 | Three configured model roles | Overrides are checked; a bad one keeps the active model |
| AI-12 | Model status | Provisional, evaluated and compatible shown correctly |
| AI-13 | Embedding model changes | Side-by-side build, joint switch, text fallback on mismatch |
| AI-14 | Plain-language explanations | Labeled, beside the original, cached by version |
| AI-15 | Source location search | Spec tests: off-allowlist, license page, approved |
| AI-16 | Shared lookup cache | All spec tests for this requirement |

## Identity and access

Full text: [Spec 2, section 15](../../specs/02-application/spec.md#15-identity-and-access).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| IAM-01 | Entra sign-in and role policies | Every endpoint denies without its role |
| IAM-02 | Four app roles | A role-by-endpoint matrix passes |
| IAM-03 | Deny by default | Assignment required is set in Bicep |
| IAM-04 | The deployer is the first Admin | The script refuses to leave no Admin |
| IAM-05 | Admin and user lists | Ambiguous names stop; a group failure is explained |
| IAM-06 | No-Admin warning | Banner and alert appear |
| IAM-07 | Development sign-in refused in Production and to other web pages | Startup fails; foreign hosts and origins get `403` |
| IAM-08 | Workload and managed identities, no keys | Bicep holds no password or key |

## Related

- [Non-functional requirements](non-functional-requirements.md)
- [Traceability](traceability.md)
- [User stories](user-stories.md)
