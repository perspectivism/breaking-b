# Non-functional requirements

How well Breaking B works, and how it is built, secured and delivered: 125 requirements with their acceptance criteria, and the values Phase A sets. Features are in [Functional requirements](requirements.md), which also explains the tables.

## Contents

- [Design values](#design-values)
- [Design, responsiveness and accessibility](#design-responsiveness-and-accessibility)
- [Security](#security)
- [Licensing](#licensing)
- [Architecture and code quality](#architecture-and-code-quality)
- [Database](#database)
- [Scalability](#scalability)
- [Observability](#observability)
- [Infrastructure and deployment](#infrastructure-and-deployment)
- [Continuous integration and delivery](#continuous-integration-and-delivery)
- [Testing](#testing)
- [Documentation](#documentation)
- [Related](#related)

Abbreviations: application programming interface (API), architecture decision record (ADR), artificial intelligence (AI), Azure Kubernetes Service (AKS), Centers for Medicare & Medicaid Services (CMS), central processing unit (CPU), Code of Federal Regulations (CFR), comma-separated values (CSV), continuous integration (CI), cross-site request forgery (CSRF), Current Procedural Terminology (CPT), GNU Affero General Public License (AGPL), Health Insurance Portability and Accountability Act (HIPAA), kibibyte (KiB), mebibyte (MiB), megabyte (MB), Model Context Protocol (MCP), object-relational mapper (ORM), protected health information (PHI), Representational State Transfer (REST), Secure Hash Algorithm (SHA), server-side request forgery (SSRF), software bill of materials (SBOM), Structured Query Language (SQL), Transport Layer Security (TLS), Uniform Resource Locator (URL), user interface (UI), Web Content Accessibility Guidelines (WCAG).

## Design values

Spec 2 leaves these to Phase A. **All are targets or starting values, not measurements.** Those marked _approved_ were accepted by the maintainer on 2026-12-08 as initial test targets; the one marked _approve_ still needs the maintainer ([open items](../open-items.md#decisions)). The rest are settings or constants that tests and measurement can change.

| Value | Set to | Why |
| --- | --- | --- |
| Reference workload (SCL-10), _approved_ | Small preset; 25 simulated users, each pausing 5 seconds between requests: 60 percent one-line pricing, 15 percent ten-line pricing, 25 percent search; one 10,000-line CSV job beside them. How it runs: [Testing](testing.md#load-tests) | A busy billing office |
| Latency (SCL-10), _approved_ | At the 95th percentile on the server: one line 200 ms, search 300 ms without semantic matching. The simulated pauses are not counted | Feels immediate |
| Bulk throughput (SCL-10), _approved_ | The 10,000 lines finish within 5 minutes of queuing, worker start included | Short enough to wait for |
| Availability (SCL-14), _approve_ | No promise for Small. Standard and Large: 99.9 percent a month, zone redundant only if the maintainer accepts its cost | Needs a cost decision |
| Lighthouse budgets (DSN-04) | Performance 90, accessibility 100 | Regressions fail `make check`; times only warn in CI, whose machines differ in speed |
| Core Web Vitals budgets (DSN-04) | Largest Contentful Paint 2.5 s, Cumulative Layout Shift 0.1, Interaction to Next Paint 200 ms | The "good" limits in [Web Vitals](https://web.dev/articles/vitals) |
| Motion and progress delay (DSN-07, WS-07) | 120 ms small, 200 ms large, ease-out; progress after 300 ms | Brief; no flicker on fast answers |
| Publication bounds (ING-13) | Reported, never held ([decision 0060](../adr/0060-change-checks-report.md)). Warning: over 10 percent of rows removed, or over 5 percent of amounts move over 25 percent. Critical: over 50 percent of rows removed, a fixed limit, or any amount more than doubles or halves. Per-dataset overrides. Drugs: critical over 4 percent double or halve, warning over 15 percent move over 25 percent | Holding kept current prices from every user; a critical finding asks an Admin to keep or roll back. Drug limits move more: in the 15 quarterly changes to October 2026, up to 2.8 and 11 percent |
| Rate limits per identity (API-03) | Pricing and search 120 a minute, applications 600; jobs and catalog loads 10 an hour; aggregate tolerance 10 percent. Without a valid sign-in, on Azure: 1,200 a minute from one internet address, counted by each pod ([ADR 0087](../adr/0087-less-trust-on-azure.md)) | Above any person's pace |
| Request limits (API-03), set in B6 | JSON bodies on `/api` and `/mcp` 1 MiB; 20 errors listed | 50 lines need a small part of the body limit; a large body never makes a large answer |
| Upload limits (BULK-03, EDI-10) | 100 MB, 50,000 claims and 10,000,000 segments of at most 4,096 characters a file; 50 lines a claim | Bytes and claims are targets. B9 streamed a synthetic file at both, set the segment limit above what it holds, and measured the reader's live memory over that file growing by at most 21 KiB ([limits](../bulk-and-edi.md#limits)) |
| Job cleanup (ADM-09, BULK-01) | Every 5 minutes, and at once after **Delete job**; 5,000 rows a transaction; an upload still being read after 1 hour is taken as stopped and deleted | An expired or deleted job is refused at once and removed within minutes; a file at the upload limits took about 3 minutes to read in B9, well inside the hour |
| Job lease (BULK-10) | 60 s, renewed every 20 s, 3 attempts | Two missed renewals before a takeover |
| Idempotency reservation (API-03) | Ends 5 minutes after the last byte received | Survives a slow upload |
| Multi-line cap (MCP-01) | 50 lines a request, REST and MCP | Larger requests are batch jobs. A worksheet import above it offers a CSV job instead |
| Lookup approval (MCP-01) | Expires after 10 minutes | Long enough to sign in |
| API deprecation period (API-05) | 6 months | Two quarterly CMS cycles |
| AI defaults (ADM-11) | 16,000 output tokens a request, the model's reasoning included; 1,000 requests a day besides web lookups; web lookup 20 requests a batch and 300 a day; thresholds of 60 and 900 billable searches | Bounded cost; see [Costs](costs.md#ai) |
| Questions (AI-01, AI-03) | 500 characters; 6 passages; 60,000 characters of trace | Placeholders until P4 measures answers and cost |
| Policy change analysis (AI-06) | At most 8 changed passages a run | Bounded cost; placeholder until P4 |
| Plain-language explanation (AI-14) | At most 600 characters | Three short sentences fit; placeholder until P4 |
| Evaluation pass marks (AI-08, AI-12) | Explanations 90 percent, citations 95 percent, all refusals; plain language 90 percent at grade 8 or below; mappings 90 percent; search 80 percent within the first 5 results ([evaluation](ai.md#evaluation)) | Placeholders until P4 |
| Meaning search cutoff (AI-02) | Cosine distance 0.6 | Placeholder until P4 measures it |
| Search reservation (AI-08) | 3 a request, with the tool calls capped at 3 | Placeholder until P4 measures it |
| Web lookup pages (AI-04, SEC-06), set in B10 | A page at most 5 MiB, fetched within 20 s after at most 5 redirects; 3 pages read and 5 tried a field; 8 passages to the model; quotes of at most 200 characters; 50 items a lookup | 200 characters is the Web IQ limit per source; the rest are placeholders until P4 |
| Source location search (AI-15), set in B10 | Up to 5 candidates a search; the release period sent is the current year | Placeholder until P4 |
| Cached findings (AI-16) | Defaults, set by an Admin for each kind: codes and descriptions 90 days; rates and price references 30. From a source without recorded terms: 24 hours | CMS updates quarterly |
| Deductible drawdown (ADJ-07) | Date of service, then line order as entered, labeled as assumed | Medicare applies it in the order it processes claims ([42 CFR 410.160(c)(2)](https://www.ecfr.gov/current/title-42/section-410.160)), which an estimate cannot know, so this is a convention |

## Design, responsiveness and accessibility

Full text: [Spec 2, section 10](../../specs/02-application/spec.md#10-user-interface).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| DSN-01 | One design system, themes and style guide | Stylelint passes; the theme persists with no flash |
| DSN-02 | Visual priorities | Visual checklist at each UI gate |
| DSN-03 | Feels fast | Skeletons, no layout shift, listed shortcuts |
| DSN-04 | Performance budgets in CI | `make check` fails below the budgets in Design values; in CI, accessibility and layout shift fail and times warn |
| DSN-05 | Design direction and review | Direction recorded; every UI gate reviewed against it |
| DSN-06 | Semantic status colors | Each status has color, icon and text; contrast passes in both themes |
| DSN-07 | Motion that never delays information | With reduced motion, no animation runs |
| DSN-08 | Three charts only, each with its numbers | Each has a table or text; no bar when parts do not add up |
| DSN-09 | Input and display rules | All spec tests for this requirement |
| RESP-01 | Widths from 320 px with no page scrolling | No horizontal overflow at 320 px |
| RESP-02 | Layout per screen | Each screen matches its wireframes |
| RESP-03 | Touch | Targets are at least 24 px; nothing needs hover |
| RESP-04 | Tests at four widths | Playwright and axe run at 320, 375, tablet and desktop |
| RESP-05 | Phone version of the primary screenshot | The manifest lists it |
| A11Y-01 | Target WCAG 2.2 AA | axe passes on every screen and keyboard flows pass; a manual review precedes "built to" in the README |

## Security

Full text: [Spec 2, section 16](../../specs/02-application/spec.md#16-security).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| SEC-01 | Threat model | Every entry point and threat has a mitigation and test |
| SEC-02 | Prompt injection by design | Every attack in the suite fails |
| SEC-03 | Safe search input | Only parameterized SQL; overlong input refused |
| SEC-04 | Safe uploads | Bombs, wrong types and oversize files refused |
| SEC-05 | Supply chain | Pins, checksums, SBOM and scans present |
| SEC-06 | SSRF protection | Private addresses and redirect tricks refused |
| SEC-07 | Headers, CSRF, rate limits and validation | Header tests pass on every route |
| SEC-08 | Container security | Restricted pod security admits every pod |
| SEC-09 | No excess PHI; no HIPAA claim | Documents say what is and is not addressed |
| SEC-10 | Vulnerability reporting | `SECURITY.md` explains it |
| SEC-11 | No key-based sign-in in Azure | Each setting is asserted in Bicep or Helm |
| SEC-12 | AKS hardening | API access restricted and upgrade channels set |
| SEC-13 | Image provenance | Deployed by digest; attestation verified |
| SEC-14 | PostgreSQL TLS verified | A wrong hostname or certificate fails |
| SEC-15 | Optional audit and Defender | Off by default, costs documented |

## Licensing

Full text: [Spec 2, section 17](../../specs/02-application/spec.md#17-licensing).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| LIC-01 | AGPL-3.0-only with dual licensing | License ADR; identifier in package metadata |
| LIC-02 | Contributor agreement | CONTRIBUTING links the maintainer's Gist |
| LIC-03 | CPT notice in the README | Exact text |
| LIC-04 | Non-affiliation statement | Exact text |
| LIC-05 | Data licensing document | Covers each listed topic |
| LIC-06 | Original name and identity | No government imagery or marks |
| LIC-07 | About page, build metadata and source link | All spec tests for this requirement |
| LIC-08 | Dependency licenses | CI fails on a license not allowed |

## Architecture and code quality

Full text: [Spec 2, section 18](../../specs/02-application/spec.md#18-architecture).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| ARC-01 | Modular monolith | Dependency rules pass as tests |
| ARC-02 | Runtime units | Each unit starts from the image |
| ARC-03 | No extra infrastructure without an ADR | None in the chart or Bicep |
| ARC-04 | ADR for every significant choice | Index generation fails on a missing status or scope |
| ARC-05 | Pragmatism | Gate review |
| QUAL-01 | Linting and formatting | One local command and CI both pass |

## Database

Full text: [Spec 2, section 19](../../specs/02-application/spec.md#19-database).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| DB-01 | Schema areas | Migrations create each area; no pricing-request table |
| DB-02 | Effective dating with exclusion constraints | An overlapping rate is refused |
| DB-03 | Indexes justified by plans | Plan tests fail on large sequential scans |
| DB-04 | Staged, atomic publication | A reader sees the old or the new version, never both |
| DB-05 | SQL-first migrations | Two Jobs at once apply each once; the previous version still works |
| DB-06 | Least-privilege roles | Each role is refused what it does not need |
| DB-07 | Reproducible history | An old bundle still prices the same |
| DB-08 | Database documents | The generated schema has no drift |
| DB-09 | Access documents and script | The read-only tunnel works |
| DB-10 | Dapper over Npgsql with COPY | No ORM is referenced; plan tests run shipped SQL |

## Scalability

Full text: [Spec 2, section 20](../../specs/02-application/spec.md#20-scalability-and-performance).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| SCL-01 | API autoscaling | The rendered chart sets an autoscaler with both triggers; on Azure, replicas follow load |
| SCL-02 | Workers scale to zero | The scaler query counts queued and expired-lease jobs only; on Azure, workers start from zero |
| SCL-03 | Node autoscaling | Bicep sets autoscaling and a system pool that always runs |
| SCL-04 | Vertical database scaling | Presets set the tier |
| SCL-05 | CPU-bound pricing | Throughput per core is measured |
| SCL-06 | Measured claims only | Every number links a result |
| SCL-07 | Size presets | Each preset builds and documents its parameters; Azure results replace placeholders |
| SCL-08 | Known limits | Documented |
| SCL-09 | Scaling document | Diagram, presets, results and limits |
| SCL-10 | Targets | Load tests pass or fail against them |
| SCL-11 | Rate limits across replicas | The aggregate holds within tolerance across processes and pods |
| SCL-12 | Connection budget | Helm values stay within it |
| SCL-13 | AI capacity | Each size preset plans a token quota; throttled AI never blocks pricing |
| SCL-14 | Partitioning and zones decided by evidence | An ADR each |

## Observability

Full text: [Spec 2, section 21](../../specs/02-application/spec.md#21-observability-and-operations).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| OBS-01 | OpenTelemetry | Traces, metrics and logs from each unit |
| OBS-02 | In-cluster Prometheus and Grafana | No managed Grafana by default |
| OBS-03 | Four dashboards as code | Each provisions and queries existing metrics |
| OBS-04 | Grafana for people given its Viewer role | Others are refused, Breaking B's Admins included; Prometheus is private |
| OBS-05 | Alerts with runbooks | Every alert links a runbook |
| OBS-06 | Degradation and recovery shown | Each drill is documented, and each automatic response is tested before deployment |
| OBS-07 | No inputs, PHI or CPT in telemetry | Log scans find none |

## Infrastructure and deployment

Full text: [Spec 2, section 22](../../specs/02-application/spec.md#22-infrastructure-and-deployment).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| INF-01 | Bicep for all Azure resources | Builds and lints |
| INF-02 | Tags and ownership records | Teardown deletes only owned resources |
| INF-03 | Collision-safe names | Built names carry a suffix; on Azure, redeploying after teardown works |
| INF-04 | Outputs store endpoints | Bicep outputs every endpoint and identifier; `--show-endpoints` reads them |
| INF-05 | Presets map to parameters | Each preset builds |
| DEP-01 | Pinned one-line deployment | The one-liner names a release |
| DEP-02 | Inputs with defaults | Enter accepts each |
| DEP-03 | Input precedence | Flags, environment, file, prompt, default |
| DEP-04 | Preflight | Each failure stops early with a fix |
| DEP-05 | Plan and cost shown first | Nothing is created before confirmation |
| DEP-06 | Final summary | The eight parts in order |
| DEP-07 | Show endpoints anywhere | With a fake Azure, the summary comes from outputs and tags alone |
| DEP-08 | Generated flags reference | No drift from `--help` |
| TDN-01 | Teardown lists and confirms | Nothing unlisted is deleted |
| TDN-02 | Deletes only what it owns | A reused group and strangers remain |
| TDN-03 | Rechecks | Reports nothing left, or what remains |
| K8S-01 | Helm chart | Lints and templates for install and upgrade |
| K8S-02 | Portable chart | Installs in `kind` with Azure values off |
| K8S-03 | Host test | Writes a passing result for the candidate |
| K8S-04 | Published images and chart | Four labels on every image |
| LOC-01 | Docker Compose stack | Starts on loopback only and prints URLs |
| LOC-02 | README quick start | Each path has one Needs line |
| LOC-03 | Local credentials | Spec tests: first start, restart, missing volume, reset |

## Continuous integration and delivery

Full text: [Spec 2, section 23](../../specs/02-application/spec.md#23-continuous-integration-and-delivery-cicd-and-repository-automation).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| CI-01 | Main workflow | Runs every listed check |
| CI-02 | Accuracy workflow | Level II golden masters and badge |
| CI-03 | CodeQL and Scorecard | Both run |
| CI-04 | Releases | Publishing is idempotent and maintainer-started |
| CI-05 | Optional deploy workflow | Federated, protected environment only |
| CI-06 | Dependabot | NuGet, npm and Docker, weekly when on; version updates are turned off |
| CI-07 | Pinned, least-privilege actions | Every action is a commit SHA |
| CI-08 | Pull request template | Has the checkboxes |
| CI-09 | README badges | Each resolves after publishing |
| CI-10 | Host test in CI | A release needs its pass |
| CI-11 | Yearly reminder | Weekly; never part of a build |

## Testing

Full text: [Spec 2, section 24](../../specs/02-application/spec.md#24-testing-and-correctness).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| TST-01 | Test types | Each listed type has a suite |
| TST-02 | Sourced expected values | Each golden master records source and date, or says unverified |
| TST-03 | Codes in tests | Level II pinned; synthetic codes rejected by the product |
| TST-04 | Licensed tier | Skipped publicly; output shows counts and positions only |
| TST-05 | Acceptance tests from the spec | Gate review |
| TST-06 | Level II screenshots | Each inspected |
| TST-07 | Accuracy report | Generated with no drift |
| TST-08 | Unverifiable accuracy stated | In the interface and documents |
| TST-09 | Disposable test database | Integration tests use only the runner |
| TST-10 | Rule coverage matrix | Generated; the endpoint matches |

## Documentation

Full text: [Spec 2, section 25](../../specs/02-application/spec.md#25-documentation).

| ID | Requirement | Accepted when |
| --- | --- | --- |
| DOCS-01 | Required documents | Every listed file exists |
| DOCS-02 | README requirements | Order and wording rules met |
| DOCS-03 | Drift prevention | CI regenerates and compares |
| DOCS-04 | Mermaid diagrams | All render |
| DOCS-05 | Everything documented | Traceability names a document for every row; the data pipeline and AI documents hold all the content the spec lists |
| DOCS-06 | Generated screenshots | Two-way and drift checks pass |
| DOCS-07 | Diagrams current | Reviewed at each gate |

## Related

- [Functional requirements](requirements.md)
- [Testing strategy](testing.md)
- [Traceability](traceability.md)
