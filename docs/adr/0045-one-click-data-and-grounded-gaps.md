# 0045: One step loads all missing data, and Ask explains what was not priced

- **Status:** Accepted
- **Date:** 2026-12-14
- **Affected scope:** ING-23, ENG-11, AI-01, RES-03, RES-04, PS-06; F1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

Pricing a date whose data is not loaded, typically a prior year, took a click per dataset. **Load data and reprice** loaded the first dataset a line reported missing and the datasets its source definition depends on. The engine reports one gap at a time, so a hospital outpatient line asked again for the hospital file, the Provider Specific File, the rule, the ambulatory payment classification (APC) file and the wage index tables in turn. The Medicare data page loaded one dataset's year at a time.

**Ask about this price** followed priced estimates only, and the model received only the calculation steps ([open item 40](../open-items.md#decisions)). A line that could not be priced has no steps, so the model had nothing to say about why, and the labels and checks on a priced line were not sent either. The maintainer asked, on 2026-12-14, that one step load everything a date needs, and that the box explain why something could or could not be priced, grounded in what the engine decided.

## Considered options

1. **Each payment system names every dataset it reads; one step loads all of them for the date.** Missing data that decides the outcome is the line's; the rest is loaded where the caller may load it.
2. **Load every dataset for the date.** One step, but it loads fee schedules a line never reads, and a held or licensed release of an unrelated dataset would stop it.
3. **Keep one dataset per step, and say how many steps remain.** The engine cannot tell what remains until the previous gap is filled.

For the box:

1. **Send the result's records beside the steps, and offer the box on every result.**
2. **Store the result for the question.** The box already reprices the same request on the same data bundle, which gives the same result ([ENG-02]); storing it adds nothing and would keep claim inputs on the server.

## Decision outcome

Chosen: option 1 in both, because it loads exactly what the line's payment rules read, in one step, and grounds every answer about a gap in the engine's own reasons.

- **Datasets.** Each payment system lists, beside its base amount datasets ([ENG-11]), the others some of its lines read (for the outpatient prospective payment system, OPPS: the hospital file, the Provider Specific File, the rule, the APC file, the inpatient wage index tables, Hospital Enrollments, and the area wage index and ZIP code areas of the fallback), plus the code set and the National Correct Coding Initiative (NCCI) tables of its edit setting. An engine test checks that every dataset the engine prices with belongs to a system.
- **Load data and reprice.** The load rule ([ING-23]) decides the state from every dataset the line reports missing and what those depend on. When the caller may load them, the step also asks for the releases covering the date of every other dataset the line's payment systems read that the caller may load; a held, refused or unlisted one of those does not stop the step, and the reprice reports it if a line needs it. A line whose code set is missing names no payment system, so the step covers every system that reads the missing data. The worksheet says how many releases the step loads.
- **Load all of a year.** The catalog response lists, for each year, every release still to load with those each needs. The Medicare data page offers **Load all of** the year shown. Its load request names the year, not the releases, so a year of any size is one request; the server resolves the year's list, with the releases of it already loading so a second request joins the first, and checks the caller's rights on each release. It reads the list only after claiming the idempotency key, so a retry returns the first load. The Representational State Transfer (REST) application programming interface (API) and the Model Context Protocol (MCP) server take the same year.
- **Wage index tables only where used.** A hospital outside the impact file ([decision 0044](0044-hospitals-outside-the-impact-file.md)) needs the inpatient wage index tables only for a line the wage index adjusts; lines with status indicators R, U and S1 are priced without them. Only a hospital without a special payment indicator reads the tables; a special wage index is the record's own. A line paid through another line's APC is checked against that APC's indicator.
- **Ask.** The box is offered on every result, including Estimate unavailable, with "Ask questions to learn more about this result, such as why a line could or couldn't be priced" and suggested questions about why. The model receives, as citable records (`R1`, …), each line's reason for being unavailable, each amount's, the attention items and their next steps, the labels, the checks and the load state, for the estimate and for a provisional or supplied-rate estimate; their dollar amounts are the engine's. Uploaded inputs still get the general questions only ([WS-05]).

### Consequences

- Good: one click prices a prior-year date, and a whole year loads in one step.
- Good: an answer about a gap cites the reason the engine gave, not a guess.
- Bad: the step can load more than a single line needs, such as the edit tables or the contractor's fees.
- Bad: a question about a large request sends more data; the size limit counts the records, so a large request names a line.

## Related

- [Data pipeline](../data-pipeline.md#loading-on-demand)
- [AI features: Ask about this price](../ai-features.md#ask-about-this-price)
- [Decision 0044: Hospitals the OPPS impact file leaves out](0044-hospitals-outside-the-impact-file.md)
- [Open items](../open-items.md)

[ENG-02]: ../../specs/02-application/spec.md#8-pricing-engine
[ENG-11]: ../../specs/02-application/spec.md#8-pricing-engine
[ING-23]: ../../specs/02-application/spec.md#7-cms-data-ingestion
[WS-05]: ../../specs/02-application/spec.md#10-user-interface
