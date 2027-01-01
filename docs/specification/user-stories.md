# User stories

Who uses Breaking B, through which entry point, and how each story is accepted. Acceptance criteria for single requirements are in [Functional requirements](requirements.md); these scenarios join them. Examples use Healthcare Common Procedure Coding System (HCPCS) Level II codes only.

Abbreviations: application programming interface (API), artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), comma-separated values (CSV), Current Procedural Terminology (CPT), Model Context Protocol (MCP), Representational State Transfer (REST).

## Contents

- [People](#people)
- [Pricing](#pricing)
- [Files](#files)
- [Integrations](#integrations)
- [Administration](#administration)
- [Operation](#operation)
- [Entry points](#entry-points)
- [Related](#related)

## People

| Person | Wants |
| --- | --- |
| **Biller** (User) | The Medicare amount for a service, and proof of it |
| **Contract analyst** (User) | Thousands of lines priced, to set or check percent-of-Medicare rates |
| **Developer** (API or Batch client) | The same answers in their own software |
| **AI agent** | Facts it can trust instead of guessing |
| **Admin** | Current data, controlled licensing and bounded cost |
| **Operator** | To install, upgrade and remove it safely |

## Pricing

**US-01 Find a code (EP-01).** As a biller, I search in everyday words.

- Given loaded codes, when I type "folding walker", then matching codes appear as I type, one row each, saying why a secondary description matched. (SRCH-01, SRCH-03, DESC-03)
- Given AI is off, when I search, then text and fuzzy results still appear. (SRCH-05)

**US-02 Price a service (EP-02).** As a biller, I price E0143 for a ZIP code and date.

- Given a covered date, when I choose **Price claim**, then the allowed amount, Medicare payment and patient responsibility come first, and the math one click away. (RES-06)
- Given the code has a new, used or rental choice, then I am asked for it and told why; a code without one does not ask. (WS-02, ENG-06)
- Given I do not say whether the deductible is met, then both outcomes are shown. (ADJ-07)

**US-03 Trust the answer (EP-02).** As a biller, I check a number by hand.

- When I select a value in the math, then I see the CMS file, row and field it came from. (EXP-03, EXP-10)
- When a check could not run, then the result says which and why. (EXP-08)

**US-04 Price a date the data does not cover (EP-02, EP-17).** As a biller, I price last year's service.

- Given a loadable release, then **Load data and reprice** comes first, and my date is priced when loading finishes. (ENG-11, ING-23)
- Given I ask for an estimate with earlier rates, then it is labeled so, with both dates. (ENG-12)
- Given nothing covers it, then the amount is blank with a reason, never $0. (RES-04)

**US-05 Price several lines together (EP-02).** As a biller, I price an encounter.

- When one line cannot be priced, then the others are, and the total becomes a subtotal naming the missing line. (ENG-09)
- When I change a value and change it back, then the earlier estimate is current again with no new request. (WS-07)

**US-06 Compare with my charge (EP-02).** As a biller, I enter a charge below the fee schedule amount. Then the result shows the cap where a lesser-of rule applies, and never says underpaid. (CHG-01, ADJ-09)

**US-07 Ask why (EP-05).** As a biller, I ask about a price.

- Then the answer cites the calculation or a CMS document, or says it found no source. (AI-01, AI-07)
- Given a line came from an upload, then only predefined general questions are offered. (BULK-08)

**US-08 Look up what is missing (EP-11).** As a biller, I approve one paid lookup.

- Before it runs, I see exactly which fields are sent. (AI-04)
- A found rate stays apart from the estimate until I check **Use this rate**. (ENG-13)

**US-09 Compare dates (EP-02).** As a contract analyst, I price the same line on two dates and see the difference and its cause. (EXP-07)

## Files

**US-10 Price a spreadsheet (EP-03).** As a contract analyst, I upload a CSV. Then flagged lines come first, each with a reason, and the download has one row per line. (BULK-01, BULK-11)

**US-11 Price claims (EP-04).** As a biller, I upload an 837.

- Then valid claims price without a claim-by-claim review, and a malformed one does not stop the rest. (EDI-01, EDI-07)
- When retention ends or I delete the job, then its inputs and results are gone. (BULK-05)

**US-12 Compare payments (EP-04, R4).** As a biller, when a payment arrives I add its 835 with every claim file it covers, or attach it to a job still kept. Then each line shows a status, and an uncertain match is withheld. (RCN-01, RCN-02)

## Integrations

**US-13 Price from software (EP-07).** As a developer, I call the REST API.

- Then the amounts, reasons and trace equal the worksheet's. (EXP-05, RES-04)
- When I repeat a job submission with the same idempotency key, then I get the same job. (API-03)

**US-14 Price from an agent (EP-08).** As an AI agent, I call an MCP tool.

- When an input is missing, then I get it as structured data with a reason. (ENG-06)
- When a paid lookup is needed, then I cannot approve it myself. (MCP-01)

## Administration

**US-15 Set up (EP-06).** As the first Admin, I finish the wizard before anyone can use the application. No license box starts ticked. (ADM-10, CPT-04)

**US-16 Stay current (EP-06, EP-09, EP-10).** As an Admin, I do nothing when CMS publishes a normal release; it appears on its own. (ING-07, ING-13)

**US-17 Handle a changed file (EP-06, EP-15).** As an Admin, I am shown what changed in a held release, and can apply a mapping pack or edit the mapping while the old data keeps serving. (ING-14, ING-15, ING-17)

**US-18 Control CPT content (EP-06).** As an Admin, I remove CPT content in one action, and nothing derived from it remains. (CPT-06)

**US-19 Watch it run (EP-13).** As someone given Grafana's Viewer role, I open Grafana with my own sign-in; nobody else can, a Breaking B Admin included. (OBS-04)

## Operation

**US-20 Deploy (EP-12).** As an operator, I run one command, see what it will create and its estimated cost, and confirm. (DEP-05)

**US-21 Remove it (EP-12).** As an operator, I tear it down, and only what it created is deleted. (TDN-02)

**US-22 Inspect the database (EP-14).** As an operator, I connect read-only with my own identity. (DB-09)

**US-23 Try AI locally (EP-16).** As an operator, I connect my own Foundry resource, and no key is written to disk. (AI-10)

## Entry points

Every [canonical entry point](../../specs/02-application/spec.md#3-canonical-entry-points) has a story:

| Entry point                         | Stories               |
| ----------------------------------- | --------------------- |
| EP-01 Search                        | US-01                 |
| EP-02 Worksheet                     | US-02 to US-06, US-09 |
| EP-03 CSV upload                    | US-10                 |
| EP-04 Claim and remittance upload   | US-11, US-12          |
| EP-05 Ask about this price          | US-07                 |
| EP-06 Admin                         | US-15 to US-18        |
| EP-07 REST API                      | US-13                 |
| EP-08 MCP server                    | US-14                 |
| EP-09 Scheduled ingestion and loads | US-04, US-16          |
| EP-10 Inbound CMS files             | US-16                 |
| EP-11 Web lookup                    | US-08                 |
| EP-12 Deployment scripts            | US-20, US-21          |
| EP-13 Grafana                       | US-19                 |
| EP-14 Database access               | US-22                 |
| EP-15 Mapping packs                 | US-17                 |
| EP-16 Local AI setup                | US-23                 |
| EP-17 Data catalog                  | US-04                 |

## Related

- [Functional requirements](requirements.md)
- [User interface](user-interface.md)
- [Testing strategy](testing.md)
