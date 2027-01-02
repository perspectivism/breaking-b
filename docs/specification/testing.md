# Testing strategy

How Breaking B proves its amounts and behavior. Accuracy comes first: a wrong price is the worst failure.

Abbreviations: application programming interface (API), artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), comma-separated values (CSV), continuous integration (CI), Current Procedural Terminology (CPT), electronic data interchange (EDI), Healthcare Common Procedure Coding System (HCPCS), Model Context Protocol (MCP).

## Contents

- [Principles](#principles)
- [Suites](#suites)
- [Accuracy](#accuracy)
- [Where accuracy cannot be proven](#where-accuracy-cannot-be-proven)
- [CMS pricer programs](#cms-pricer-programs)
- [Load tests](#load-tests)
- [Entry points](#entry-points)
- [Test data](#test-data)
- [What runs where](#what-runs-where)
- [Related](#related)

## Principles

- Tests come from requirements, not from the code, and carry the requirement ID.
- **No invented prices.** An expected amount has an official source and retrieval date beside it, or is labeled _unverified_.
- Three kinds, never confused: _verified_ (an independent official amount), _formula_ (a synthetic case citing CMS's formula) and _plumbing_ (a labeled fake rule).
- A failing test is never skipped, deleted or rewritten to match the code.

## Suites

| Suite | Proves | Tool |
| --- | --- | --- |
| Engine | Rules, traces, totals, gaps; properties such as "a reduction never raises a price" | .NET unit and property tests |
| Accuracy | Published amounts reproduced, HCPCS Level II | .NET, pinned data |
| Licensed tier | The same for CPT, locally | .NET; output shows counts and row positions only |
| Architecture | Dependency rules | ArchUnitNET |
| Ingestion | Layouts, holds, atomic publication, terms | Recorded pages, synthetic files |
| Integration | Constraints, roles, plans, leases | `scripts/dev/with-test-db.sh` |
| Catalog | Search ranking, descriptions, geography | .NET |
| API, MCP | Contracts, roles, errors, examples | In-process host |
| Bulk | Parsing, states, privacy, fuzzing | Synthetic files |
| Admin | Settings, approvals, audit | .NET |
| AI (fakes) | Grounding, refusals, injection, ledger | Fake client, recorded responses |
| Browser | Every screen, at 320 and 375 px, tablet and desktop, both themes | Playwright |
| Accessibility | WCAG rules on every screen | axe |
| Script | `deploy.sh`, `teardown.sh`, `ai-setup.sh`, the bundled release assets, build metadata, the mapping pack, the release's wait for the host test | Fake `az` and `gh`, throwaway Git repositories |
| Load | Targets and throughput | k6 |
| CI check | Lint, drift, licenses, Bicep, Helm, schemas | GitHub Actions |
| Host test | Compose and Helm in `kind` | `scripts/dev/host-test.sh` |
| Deployment (Phase P) | DS-01 to DS-25 | Azure |
| Gate review | What only judgment can check | Independent reviewer |

WCAG is the Web Content Accessibility Guidelines.

## Accuracy

| System | Expected amounts from | Public CI | Independent? |
| --- | --- | --- | --- |
| Equipment | CMS's grid file, checked against prices loaded from its text file | Yes | Partly: two CMS files of one release |
| Ambulance | Published amounts, and CMS's documented formulas | Yes | Partly: mileage and super rural by formula. Base rates follow it only within rounding, so they are not counted |
| Drugs | Published limits with CMS's documented rounding | Yes | Limits no; arithmetic by formula |
| Physician | National payment amount file | Level II rows, if terms permit; otherwise local | Yes, for national amounts |
| Anesthesia | Published factors reproduced by formula | Yes, without codes | Factors only |
| Laboratory | Published rates | Level II rows | No |
| Contractor schedule | The contractor's published amounts | No: local licensed tier only (First Coast's terms) | Partly: non-participating amounts and limiting charges by formula |
| ASC | First Coast's published ASC amounts for Florida | No: local licensed tier only (First Coast's terms, and most rows are Level I) | Yes: CMS's national rates wage adjusted by formula |
| OPPS | The manual's worked examples; what [CMS's code editor and OPPS Pricer](#cms-pricer-programs) return for made-up claims; published rates before wage adjustment | Worked examples; the rest is licensed | Yes, except the published rates |

_Independent_ means the check could catch a wrong calculation. Comparing a loaded value with the file it came from catches only loading and selection mistakes, and the accuracy report says so. Where the manual's own worked examples are used (the [outpatient copayment](../payment-systems/opps.md#cost-sharing) and [limiting charge](../payment-systems/physician-fee-schedule.md#participation-and-the-limiting-charge)), they count as verified; the physician formula example is never used, since it contradicts its formula.

**For the maintainer, licensed tier:** place licensed files in `data/licensed/`, run the licensed suite, and report only its counts. The suite reads CMS's expected amounts from those files at run time, so nothing is copied by hand.

## Where accuracy cannot be proven

| Area | Why | How users are told |
| --- | --- | --- |
| Medicare's final payment | Claims history and contractor judgment | Every result says it is an estimate |
| Deductible order | Depends on [claim processing order](non-functional-requirements.md#design-values) | Labeled as assumed. Tests reorder lines: with one coinsurance rate and no cap, totals must not change beyond rounding; with mixed rates they follow the labeled order |
| Rule interactions | Few official worked examples | Evidence status in the rule coverage matrix |
| Confidential unit limits | CMS does not publish them | "No published MUE was found" (medically unlikely edit) |
| Outliers, elected copayments | Need hospital data | Flagged, not calculated |
| Contractor adjustments to ambulance rates | Contractors keep the official files | A limitation on each ambulance result |

## CMS pricer programs

PS-07 asks for CMS's published pricer programs and other existing implementations to be evaluated as validation references only. Evaluated 2026-12-12, and run 2027-01-01, from [CMS's Pricer source code and software page](https://www.cms.gov/pricersourcecodesoftware):

- **Which systems.** CMS publishes pricers for ten prospective payment systems, each as an executable Java archive and as Java source code: skilled nursing facility, end-stage renal disease, federally qualified health center, home health, hospice, inpatient, inpatient psychiatric, inpatient rehabilitation, long-term care hospital and outpatient (OPPS). It no longer posts COBOL source (since January 2022) and offers no OPPS web or PC pricer. Of the systems Breaking B prices, only OPPS has one; the physician, equipment, ambulance, laboratory, drug and ASC amounts are published directly and compared as such ([accuracy](../accuracy.md)).
- **What the OPPS Pricer is.** Version 2026.2 v2.16.0 is a Representational State Transfer (REST) service on Java 17 (`POST /price-claim`) for claims from 2020 on. It bundles APC rates, CBSA wage indexes, out-migration adjustments and the list of hospitals subject to the 340B offset, keyed by APC, CBSA and CCN, with no Level I content. It takes each line as the Integrated Outpatient Code Editor (I/OCE) leaves it: payment APC, status indicator, payment indicator, discounting formula, packaging and payment adjustment flags, and APC service units, with the hospital's provider data. So it can check the calculation after classification (wage adjustment, multiple procedure discount, deductible, copayment and its cap), not packaging, which the I/OCE decides; CMS publishes that as a Java program too ([quarterly release files](https://www.cms.gov/medicare/coding-billing/outpatient-code-editor-oce/quarterly-release-files)), with licensed content. CMS says the source "cannot be compiled or executed as-is" and gives no support outside its own claims processing; the downloads have no license page.
- **How Breaking B uses it.** As a reference, never as code or data. Where the manual is silent, its rules are cited on the [OPPS page](../payment-systems/opps.md#multiple-procedures): how the discount spreads across units, and the copayment cap per line. Its outputs are expected amounts (TST-02): `tests/BreakingB.Accuracy.Tests/Data/opps-2026-10-claims.csv` holds 363 made-up claims of Level II codes with what the I/OCE V27.3 and then the Pricer returned for each of their 1,096 lines, and `OppsProgramLicensedTests` prices the same claims from CMS's files ([result](../payment-systems/opps.md#validation)). The programs need a Java runtime, which the repository does not carry, so a new quarter's file is made by hand: run the claims through the I/OCE of that quarter, give its output to the Pricer, and record both versions and the date in the test.
- **Other implementations.** None is used: an implementation CMS does not publish is not an official source of expected amounts (TST-02).

## Load tests

The k6 run for the [reference workload](non-functional-requirements.md#design-values), the same each time (SCL-10):

- **Users:** 25, each with its own test identity so rate limits stay on, looping: choose an action, send it, wait for the answer, pause 5 seconds. Pass or fail uses the server's own request timing, so neither the pause nor the network counts; k6's timing is recorded beside it. One-line pricing and search are judged; ten-line pricing is recorded.
- **Choice:** a fixed random seed decides each user's actions and inputs.
- **Search:** one request per action, from a committed list of 100 queries, without semantic matching. A quarter each: exact HCPCS Level II codes, the first letters of a word (as while typing), everyday phrases, and misspellings. Queries repeat, as in real use.
- **Pricing:** committed one-line and ten-line HCPCS Level II requests on covered dates.
- **Job:** a committed generator writes the 10,000-line CSV, submitted when measuring starts with no worker running, and timed from queued to complete. Locally, without KEDA (Kubernetes Event-driven Autoscaling), the script starts the worker once the job is queued, so the autoscaler's own delay is measured only on Azure.
- **Scaling:** after k6, eight such files run with one, two and four workers, each of which has priced a file before the clock starts, and `tests/load/throughput.js` counts one-line prices a second from one and from two API processes (SCL-06). Each round runs three times and the median counts. Recorded, not judged.
- **Processors:** locally, each API and worker process is held to one processor, as a pod's CPU limit would; PostgreSQL and k6 are not held.
- **Phases:** 2 minutes of warm-up, discarded; then 10 minutes measured.
- **Record:** commit, seed and pinned releases; on Azure, the size preset and the virtual machine and database sizes too. A local run says how many processors each process had and nothing else about the machine; only an Azure run supports a claim about Azure.

The files: `tests/load/reference.js` (the k6 script; the server's time comes from the `Server-Timing` header the API adds to every `/api` answer), `tests/load/queries.json`, `tests/load/throughput.js` (the scaling run), `tests/load/requests.json` (codes priced by state on 2026-08-03, a date the loaded CMS releases cover, so no ZIP code is needed) and `tests/load/make-csv.mjs`. `scripts/load-test.sh` runs it on one machine with a disposable database and the public CMS data ([development](../development.md#load-test)), and checks first that every committed request prices; [scaling](../architecture/scaling.md#load-test-results) records the results.

## Entry points

| Entry point | Suites |
| --- | --- |
| EP-01 Search, EP-02 Worksheet, EP-17 Catalog | Browser, accessibility, API |
| EP-03 CSV, EP-04 EDI | Bulk, browser; log scans; fuzzing |
| EP-05 Ask, EP-11 Web lookup | AI (fakes), browser; Phase P evaluations |
| EP-06 Admin | Admin, browser |
| EP-07 API, EP-08 MCP | API, MCP; DS-25 and P1 |
| EP-09 Schedule and loads, EP-10 Files, EP-15 Mapping packs | Ingestion, integration; DS-15 and DS-16 |
| EP-12 Deployment | Script, CI check, host test; DS-01 to DS-14 and DS-21 to DS-24 |
| EP-13 Grafana | Host test; P1 |
| EP-14 Database access | Script; DS-19 |
| EP-16 Local AI setup | Script; DS-18 |

## Test data

- **Codes:** real HCPCS Level II, pinned to a release and date. Where Level II cannot exercise a rule, `TEST-0001` style codes, supplied only by the test host; the shipped product rejects them.
- **CMS files:** small extracts of public files where recorded terms permit, otherwise synthetic files in the same layout.
- **Claims:** written from scratch, fictional, with identifiers that fail their check digits.
- **AI:** recorded responses, refreshed in P4.

## What runs where

| Place                | Runs                                               |
| -------------------- | -------------------------------------------------- |
| Dev container        | Everything except Docker, `kind` and Azure         |
| Public CI            | The same plus the host test; not the licensed tier |
| Maintainer's machine | Host test and licensed tier                        |
| Azure, Phase P       | Deployment, load and real models                   |

Integration tests start a disposable database inside the same command, and never use the Compose database.

## Related

- [Traceability](traceability.md)
- [Definition of done](releases.md)
- [Pricing engine](pricing-engine.md)
