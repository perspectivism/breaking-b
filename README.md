<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/brand/banner-dark.png">
    <img src="docs/brand/banner-light.png" alt="Breaking B: Medicare Part B estimates, with the math shown" width="640">
  </picture>
</h1>

<!-- Badges activate once the repository is pushed and each workflow has run once. -->
<!-- prettier-ignore-start -->
[![Continuous integration](https://github.com/perspectivism/breaking-b/actions/workflows/ci.yml/badge.svg)](https://github.com/perspectivism/breaking-b/actions/workflows/ci.yml)
[![Accuracy (HCPCS Level II)](https://github.com/perspectivism/breaking-b/actions/workflows/accuracy.yml/badge.svg)](docs/accuracy.md)
[![License: AGPL-3.0-only](https://img.shields.io/github/license/perspectivism/breaking-b)](LICENSE)
[![Release](https://img.shields.io/github/v/release/perspectivism/breaking-b)](https://github.com/perspectivism/breaking-b/releases)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/perspectivism/breaking-b/badge)](https://scorecard.dev/viewer/?uri=github.com/perspectivism/breaking-b)
[![CodeQL](https://github.com/perspectivism/breaking-b/actions/workflows/codeql.yml/badge.svg)](https://github.com/perspectivism/breaking-b/actions/workflows/codeql.yml)
<!-- prettier-ignore-end -->

**Breaking B breaks down what Medicare Part B pays, step by step: an estimate for one service or a whole claim, what the patient owes, and the math and official source behind every number.** Type a code or a description, a date of service and a ZIP code. It finds every Medicare price list that applies, applies Medicare's payment rules, and gives each number with the file and row it came from at the Centers for Medicare & Medicaid Services (CMS). It is free and open source, and runs on your own computer or in your own Azure subscription.

It covers Original Medicare (fee-for-service) Part B: not Medicare Advantage plans, Medicaid or commercial payers, whose rates and rules differ, nor what Medicare owes when it pays second. It prices a service; it does not decide whether Medicare covers it for a patient.

Price one service, a visit or a whole claim file. See which lines Medicare's coding edits would deny before you bill. When Medicare's payment arrives, compare it with the estimates to list the lines paid less or more than estimated, or denied. Programs and artificial intelligence (AI) assistants get the same estimates. Optional AI answers questions about an estimate and cites the calculation and CMS documents; it never calculates a price.

**Try it:** [run it on your computer](#run-locally) with two commands, or [deploy it for your organization](#deploy-to-azure). There is no hosted version: you, or someone in your organization, runs it.

<table>
  <tr>
    <th>Price a claim</th>
    <th>Check what Medicare paid</th>
  </tr>
  <tr>
    <td><img src="docs/screenshots/results.png" alt="An estimate for a synthetic cane with the estimated total and who pays it, a note that the Part B deductible was not entered, the allowed amount of $80.00, who pays it if the deductible is met and if none of it is paid, an Attention note naming the rental check it needs claims for, and the math: the amount Medicare allows and, if the deductible is met, what the patient and Medicare pay." width="407"></td>
    <td><img src="docs/screenshots/job-reconciliation.png" alt="A complete 837P job's payment reconciliation: a bar and five boxes with the share of lines that match, the amounts paid less and more than estimated, a denied line and a line not compared; two codes to check, each with its amounts; the lines, most money to check first, each with its estimated payment, what Medicare paid, the difference, the result with its reason in words, and the adjustments as reported; the downloads; and the 835 file and the comparison with an earlier day, folded." width="383"></td>
  </tr>
</table>

_Left: one service priced, with what Medicare allows, what Medicare and the patient each pay, what to check before billing, and the math behind each number. Right: what Medicare paid on a claim file compared with the estimates, most money to check first. Select a picture to enlarge it. Screenshots use synthetic test data, not CMS amounts._

Breaking B is an independent open-source project. It is not affiliated with, endorsed by, or sponsored by the Centers for Medicare & Medicaid Services (CMS).

## Contents

- [Why Breaking B](#why-breaking-b)
- [How it works](#how-it-works)
- [Features](#features)
- [Quick start](#quick-start)
- [Using the MCP server](#using-the-mcp-server)
- [Scaling](#scaling)
- [Remove Breaking B](#remove-breaking-b)
- [Code set licensing](#code-set-licensing)
- [Documentation](#documentation)
- [Development](#development)
- [Contributing](#contributing)
- [License](#license)

## Why Breaking B

**The problem.** Medicare Part B has no single price list. An office visit, a brace, a drug, an ambulance trip and a hospital outpatient procedure are each paid from a different one, with its own files, rules and updates through the year. What Medicare pays also depends on where and when the service was given, who gave it and what else is on the claim. Working out one price by hand means finding the right file, the right row and every rule that applies.

**Free and open source.** No Medicare fee schedule expertise required: search a code or description and Breaking B works out which payment systems apply.

**Who it is for.**

- **Billers and coders.** Price a claim before it goes out: what Medicare allows for each line, what Medicare and the patient each pay, which lines Medicare's coding edits would deny, and what could not be checked.
- **Practice and billing managers.** Upload a claim file and get every claim priced. When Medicare pays, add its remittance file and get the lines paid less or more than estimated, or denied, for a person to check, the most money first. An uploaded file is never stored: only the fields pricing needs are kept, for 24 hours by default, and no patient, provider or claim identifier, date or amount from it goes to AI. If you select **Explain in plain language** on a line, only its code and official description are sent. Breaking B makes no claim of compliance with the Health Insurance Portability and Accountability Act (HIPAA): your organization decides where it may run ([privacy](docs/bulk-and-edi.md#privacy)).
- **Developers and AI agents.** The same estimates over a Representational State Transfer (REST) application programming interface (API) and a Model Context Protocol (MCP) server, each number with its source, and the same result every time for the same inputs and data.

**What makes it different.**

- **One place for Part B pricing.** Physician fee schedule, hospital outpatient (Outpatient Prospective Payment System, OPPS), ambulatory surgical center (ASC), anesthesia, ambulance, durable medical equipment, prosthetics, orthotics and supplies (DMEPOS), clinical lab, Part B drugs, vaccine administration and the clinicians a critical access hospital bills for, priced side by side. Results are Original Medicare Part B estimates, not adjudicated payments: Breaking B prices contractor-priced services from Medicare contractor fee schedules where it has them, flags the rest, and says which checks it could not complete.
- **Hospital outpatient claims, start to finish.** Medicare uses two programs: the Integrated Outpatient Code Editor (I/OCE) decides which services are paid separately, bundled or discounted, and the OPPS Pricer prices them. Breaking B does both with its own independent implementation of Medicare's published rules. It does not run, call or include code from either program. It shows why each line was paid, bundled or reduced, and prices the physician, drug, lab and equipment lines beside it. In testing, its [results were compared](docs/specification/testing.md#cms-pricer-programs) with both: bundling with the I/OCE for 2026 and 2027, and prices with the OPPS Pricer for 2026, the newest CMS has published. It does not replace all of the I/OCE's claim checks: diagnosis and revenue codes, for example, are not checked.
- **Office visits and surgeries too.** Services billed with Current Procedural Terminology (CPT) codes are priced once an Admin accepts, during setup, the license CMS shows for its files. Medicare's coding edit tables need the same acceptance, also to check other codes; without it each line says that the edits were not checked. Your organization needs the right to use CPT: [Code set licensing](#code-set-licensing).
- **Every number explained.** Each result shows the formula with the real values substituted, every adjustment in the order CMS applies it, the dataset version, the source file and row each value came from, and a link to the CMS source.
- **Checked against CMS.** The [accuracy report](docs/accuracy.md) compares equipment, ambulance, drug and laboratory travel prices with amounts CMS publishes, to the cent, on every change, and says what each comparison can and cannot prove. Physician, hospital outpatient, surgical center and laboratory prices are compared where the licensed files are held; each [payment system's page](docs/payment-systems/README.md) says how.
- **Past and upcoming dates.** Prices are calculated against the data and rules in effect on the date of service, so past claims price correctly after CMS publishes new rates. The 2027 physician, hospital outpatient and surgical center payment rules are built in; hospital outpatient and surgical center estimates use CMS's final-rule rates, labeled, until it posts the January 2027 files.
- **Kept current automatically.** Breaking B checks CMS every day for new and corrected files, checks each one, and holds a file that fails a check while the last good one keeps pricing. A file that changed far more than usual is flagged for an Admin, who can roll it back. When a publisher moves a source, optional AI can help an Admin find its new location.
- **Yours to run.** One computer with Docker, or your own Azure subscription with Microsoft Entra sign-in, a private database and no stored secrets ([estimated cost](docs/specification/costs.md)).

**Why not just ask an AI?** Large language models can explain Medicare payment concepts, but they cannot reliably price a claim: they may not have current fee schedule data, they produce confident but invented dollar amounts, they can answer the same question differently twice, and they leave no audit trail. Breaking B is deterministic: the same inputs and data version always produce the same result, with every step shown.

**How Breaking B works with AI.** Through the MCP server, an AI agent gets exact, sourced numbers from Breaking B and handles the explanation. Inside the app, _Ask about this price_ answers questions about a specific calculation, citing the calculation steps and CMS documents. Answers are grounded in an index of official CMS documents using retrieval-augmented generation (RAG). When Breaking B has no code, description or rate for a service, it first offers to load the official CMS data that covers it; an optional paid web lookup can then find what is still missing and shows where it came from, and a web rate enters an estimate only if you choose to use it.

## How it works

```mermaid
flowchart TD
  U["User or AI agent"] --> S["Search a code, description or term"]
  S -.-> L["Optional paid web lookup<br/>for missing codes and rates, with sources"]
  U --> F["Upload CSV or EDI file<br/>(837P, or 837I outpatient)"]
  F --> X["Extract pricing inputs<br/>raw file never stored"]
  S --> I["Enter date of service, units,<br/>location when required<br/>(extra fields appear only when needed)"]
  X --> W["Pricing worksheet<br/>review flagged claims"]
  I --> W
  W --> E["Pricing engine<br/>finds every applicable payment system"]
  E --> R["Applies CMS rules and adjustments"]
  R --> B["Results: step-by-step math<br/>Estimated Medicare payment · patient responsibility · charge review · sources"]
  B --> Q["Ask about this price<br/>AI explains, with citations<br/>(claims from uploaded files:<br/>general questions only, without AI)"]
  B --> O["Download results (bulk jobs)"]
  B --> C["Optional: compare with an 835 remittance<br/>payment reconciliation report"]
  D[("Versioned CMS and contractor data<br/>updated automatically")] -.-> E
```

The diagram shows the pricing path for users and AI agents. Every entry point, including the REST API, administration, ingestion and deployment, is listed in [Spec 2, section 3](specs/02-application/spec.md#3-canonical-entry-points).

Architecture details: [docs/architecture/overview.md](docs/architecture/overview.md) · Data pipeline: [docs/data-pipeline.md](docs/data-pipeline.md)

## Features

| Feature | Status | Details |
| --- | --- | --- |
| Pricing across nine Medicare Part B payment systems, side by side | Available | [docs/payment-systems/](docs/payment-systems/README.md) |
| Payment rules, such as National Correct Coding Initiative (NCCI) edits and multiple procedure, bilateral and assistant at surgery reductions | Available | [docs/reference/rule-coverage.md](docs/reference/rule-coverage.md) |
| Step-by-step math with CMS sources | Available | [docs/pricing-explanations.md](docs/pricing-explanations.md) |
| Medicare payment and patient responsibility breakdown | Available | [docs/pricing-explanations.md](docs/pricing-explanations.md) |
| Check what Medicare paid: compare an 835 remittance file with the estimates (payment reconciliation) | Available | [docs/bulk-and-edi.md](docs/bulk-and-edi.md#payment-reconciliation) |
| Unified search: codes, descriptions, everyday terms | Available | [docs/search.md](docs/search.md) |
| Historical pricing by date of service | Available | [docs/pricing-explanations.md](docs/pricing-explanations.md) |
| Compare dates: a price on two dates, or across a date range with a chart | Available | [docs/pricing-explanations.md](docs/pricing-explanations.md#other-dates) |
| Bulk pricing from comma-separated values (CSV) files | Available | [docs/bulk-and-edi.md](docs/bulk-and-edi.md) |
| Bulk pricing from electronic data interchange (EDI) claim files (837P, 837I outpatient) | Available | [docs/bulk-and-edi.md](docs/bulk-and-edi.md) |
| Uploads read in memory and never stored; kept fields deleted after 24 hours by default | Available | [docs/bulk-and-edi.md](docs/bulk-and-edi.md#privacy) |
| Charge review: submitted charges compared with fee schedule amounts | Available | [docs/bulk-and-edi.md](docs/bulk-and-edi.md) |
| REST API (OpenAPI) and MCP server | Available | [docs/api.md](docs/api.md) · [docs/mcp.md](docs/mcp.md) |
| Automatic CMS updates with validation and versioning | Available | [docs/data-pipeline.md](docs/data-pipeline.md) |
| Data catalog: load any year CMS lists, then reprice | Available | [docs/data-pipeline.md](docs/data-pipeline.md) |
| Contractor-priced services from Medicare contractor fee schedules | Available | [docs/payment-systems/](docs/payment-systems/README.md) |
| CMS coverage and payment status indicators, shown as reference information | Available | [docs/pricing-explanations.md](docs/pricing-explanations.md) |
| Reference amounts and published prices for services Medicare doesn't pay | Available | [docs/pricing-explanations.md](docs/pricing-explanations.md) |
| Worksheet with pasted rows and repricing | Available | [docs/pricing-explanations.md](docs/pricing-explanations.md) |
| Optional AI on your own Microsoft Foundry resource: plain-language explanations, everyday-language search, and help adapting to CMS file changes | Available | [docs/ai-features.md](docs/ai-features.md) |
| Claim questions answered without AI: what is wrong with this claim, what the patient owes for each line, which modifiers each line needs | Available | [docs/ai-features.md](docs/ai-features.md#ask-about-this-price) |
| _Ask about this price_, grounded in the calculation | Available | [docs/ai-features.md](docs/ai-features.md#ask-about-this-price) |
| Web lookup for missing codes, descriptions and rates, with sources | Available | [docs/ai-features.md](docs/ai-features.md) |
| Glossary popovers for billing terms | Available | [docs/glossary.md](docs/glossary.md) |
| Entra ID sign-in with Admin and User roles | Available | [docs/security/access-control.md](docs/security/access-control.md) |
| Administration: guided setup, release approval and rollback, webhook notifications, audit log | Available | [docs/deployment/first-run.md](docs/deployment/first-run.md) · [docs/security/access-control.md](docs/security/access-control.md) |
| Monitoring: metrics, dashboards and alerts, with runbooks | Available | [docs/specification/operations.md](docs/specification/operations.md) · [docs/runbooks/](docs/runbooks/README.md) |
| Accessibility: designed for Web Content Accessibility Guidelines (WCAG) 2.2 AA; manual screen reader review still to do | In testing | [docs/accessibility.md](docs/accessibility.md) |

## Quick start

To try Breaking B, run it locally. For your organization, deploy it to Azure.

### Deploy to Azure

**Guide:** [Deploy to Azure](docs/deployment/azure.md): options, costs, prerequisites and troubleshooting.

**Needs:**

- An Azure subscription where you can create resources and app registrations.
- A domain you own. People reach Breaking B at a hostname on it, such as `breaking-b.example.com`; Grafana gets a second one, such as `breaking-b-grafana.example.com`. You add their Domain Name System (DNS) records, or name an Azure DNS zone for the domain, and supply a certificate for both, during the deployment or after.
- A terminal on Linux, macOS or Windows Subsystem for Linux (WSL) with bash 5 or later, the Azure command-line interface (CLI), jq and curl, signed in with `az login`. The script lists anything missing. [Azure Cloud Shell](https://shell.azure.com) also works, but ends a session after 20 minutes without typing, and a deployment can take longer.

<!-- x-release-please-start-version -->

```bash
curl -fsSL https://github.com/perspectivism/breaking-b/releases/download/v0.1.0/deploy.sh | bash
```

<!-- x-release-please-end -->

Accept the defaults and confirm the cost estimate. The script prints your web addresses; to print them again, download `deploy.sh` from the release and run `bash deploy.sh --show-endpoints` on any signed-in machine. Sign in to the web app, where you are an Admin, and finish [first-run setup](docs/deployment/first-run.md).

The command installs the release its address names. To read the script before running it, download `deploy.sh` from that release.

### Run locally

**Guide:** [Run locally with Docker Compose](docs/deployment/docker-compose.md): what runs, other ports, credentials, removing it and troubleshooting.

**Needs:** Docker and git.

```bash
git clone https://github.com/perspectivism/breaking-b && cd breaking-b
docker compose up --build
```

The first start builds the app and downloads Medicare's public files, which takes several minutes; each kind of service can be priced as soon as its files arrive.

Open the app at <http://127.0.0.1:8080/>, where you are signed in as an Admin, and finish [first-run setup](docs/deployment/first-run.md). The other addresses:

- API docs: <http://127.0.0.1:8080/openapi>
- Grafana: <http://127.0.0.1:3000/grafana/d/breakingb-application>
- PostgreSQL: `127.0.0.1:5432`, database `breakingb` ([access](docs/deployment/database-access.md#local))

### AI features (optional)

AI features run on a Microsoft Foundry resource in your own Azure subscription; pricing works without them.

**What goes to AI when you use these buttons:**

- **Explain in plain language** sends that line's code and its official description, and nothing else from the claim. With web lookup on, it may also search the web for the code.
- **Ask about this price** sends the question as typed, with the claim's codes, amounts and calculation steps, so leave patient details out of it. For a claim opened from an uploaded file, only ready-made questions are offered, and they are answered without AI.

**Guide:** [AI features](docs/ai-features.md): what each does, setup and administration.

- **Azure:** `deploy.sh` asks whether to turn them on.
- **Locally:** run `scripts/ai-setup.sh`. It needs the Azure CLI signed in as you, and a second account that Breaking B itself uses; [local setup](docs/ai-features.md#local-setup) shows how to make it.

**Other ways to deploy:** [Azure Developer CLI (azd)](docs/deployment/azd.md) · [Helm](docs/deployment/helm.md)

## Using the MCP server

<!-- Generated from docs/reference/mcp-tools.json by scripts/build/api-reference.mjs. -->

AI agents get the same sourced estimates as the web app and REST API, through 11 tools:

- `explain_price`: The step-by-step math for a price result.
- `get_dataset_status`: The CMS releases being priced with, and the dates of service each prices.
- `get_glossary`: Billing terms with their definitions and sources.
- `get_load_status`: Where a load stands: each release loading, loaded, failed or refused, and why.
- `get_required_inputs`: Which inputs each line needs to be priced, and why, before calling price.
- `list_catalog`: Every release the publisher lists, and whether it is ready to price, loading or available to load.
- `price`: Estimate Medicare Part B amounts for up to 50 lines of one patient, from CMS data.
- `request_load`: Ask to load releases from the catalog, such as the ones a price result's load step names, or all of a year.
- `search_codes`: Find codes loaded for a date of service, by code, part of one, words from the description, everyday names of a kind of service such as "office visit" or "e/m", or, when AI is available, their meaning.
- `search_modifiers`: Find modifiers loaded for a date of service, by modifier or words from the description: CMS's Level II modifiers and, while CPT content is served over MCP, the CPT modifiers Breaking B prices with.
- `web_lookup`: Ask to look up a missing code, description or rate on the web, when the instance has web lookup on.

Add it to Claude Code or Codex, with your own address and the client ID from the deployment's summary:

```bash
# Claude Code
claude mcp add --scope user --transport http --client-id <client-id> breaking-b https://<your-host>/mcp
claude mcp login breaking-b

# Codex
codex mcp add breaking-b --url https://<your-host>/mcp --oauth-client-id <client-id>
codex mcp login breaking-b
```

A local instance needs no client ID and no sign-in: leave `--client-id` or `--oauth-client-id` out and skip the login command.

The web app's **AI assistants** page has these commands filled in for your instance. More: [Connecting](docs/mcp.md#connecting).

<!-- End of generated section. -->

See [docs/mcp.md](docs/mcp.md).

## Scaling

**Breaking B scales horizontally.** Prices are calculated from memory, so more API pods handle more requests. Bulk jobs run on separate workers that start when a job is queued and stop when the queue is empty.

| Pods on Azure Kubernetes Service | Small  | Standard | Large   |
| -------------------------------- | ------ | -------- | ------- |
| API                              | 1 to 3 | 2 to 6   | 3 to 12 |
| Bulk job workers                 | 0 to 2 | 0 to 5   | 0 to 10 |

**More workers finish a queue of files sooner, and more API processes price more claims:**

| Running     | Bulk claim lines a second | One-line prices a second |
| ----------- | ------------------------- | ------------------------ |
| 1 process   | 885                       | 1,174                    |
| 2 processes | 1,781                     | 2,209                    |
| 4 processes | 4,040                     | Not measured             |

**Response times:**

| Measured | Target | Result |
| --- | --- | --- |
| Price one line with 25 users, 95th percentile | Under 200 ms | 9.9 ms |
| Search for a code with 25 users, 95th percentile | Under 300 ms | 143.6 ms |
| Price a 10,000-line file from queued, including the start of the worker | Under 5 minutes | 43 seconds |

Measured locally in January 2027, each API and worker process limited to one processor, with equipment, ambulance and drug services and no NCCI edits. Azure results will follow. One worker prices one file, so extra workers shorten the queue, not a single file.

How it was measured, size presets and known limits: [docs/architecture/scaling.md](docs/architecture/scaling.md)

## Remove Breaking B

In the same kind of terminal:

<!-- x-release-please-start-version -->

```bash
curl -fsSL https://github.com/perspectivism/breaking-b/releases/download/v0.1.0/teardown.sh | bash
```

<!-- x-release-please-end -->

The script lists everything it will delete and asks for confirmation. Details: [docs/deployment/teardown.md](docs/deployment/teardown.md)

## Code set licensing

Current Procedural Terminology (CPT) codes are Level I of the Healthcare Common Procedure Coding System (HCPCS).

**CPT® licensing.** Breaking B's source and release images ship without CPT content. CPT is copyrighted by the American Medical Association. The application can download CMS files containing CPT codes and descriptions, which are subject to AMA license terms. Whether your organization may use CPT in this software, and with its AI features, is between it and the AMA: ask whoever holds its CPT license, often compliance or the owner of the billing system's contract, before an Admin accepts the license during setup. Without it, Breaking B still prices Level II services: drugs, supplies, equipment, ambulance, and the G and Q codes.

Details on CMS public data and CPT handling: [docs/data-licensing.md](docs/data-licensing.md)

## Documentation

- [Architecture overview](docs/architecture/overview.md) · [Database design](docs/architecture/database.md) · [Scaling](docs/architecture/scaling.md)
- [Architecture decision records](docs/adr/README.md)
- [Access control](docs/security/access-control.md) · [Threat model](docs/security/threat-model.md) · [Security policy](SECURITY.md)
- [Deployment](docs/deployment/README.md) · [First-run setup](docs/deployment/first-run.md) · [Runbooks](docs/runbooks/README.md)
- [Accuracy](docs/accuracy.md) · [Payment systems](docs/payment-systems/README.md) · [Rule coverage](docs/reference/rule-coverage.md)
- [Dataset inventory](docs/reference/dataset-inventory.md) · [Known limitations](docs/known-limitations.md)

## Development

Develop in the dev container on your machine. Setup, tests and conventions: [docs/development.md](docs/development.md).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) and the [code of conduct](CODE_OF_CONDUCT.md). Contributors sign a Contributor License Agreement on their first pull request.

## License

Breaking B is licensed under the [GNU Affero General Public License v3.0 only](LICENSE) (`AGPL-3.0-only`).
