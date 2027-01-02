# Yearly update: prepare Breaking B for a new year

A reusable specification, run once each fall for the next calendar year, YEAR below. Follow it by hand as a checklist, or give it to an artificial intelligence (AI) coding agent with the [starter prompt](starter-prompt.md). Most of a year's data loads by itself; this covers what does not. The [weekly check](../../docs/development.md#yearly-update) says when it is due ([Spec 2, CI-11](../02-application/spec.md#23-continuous-integration-and-delivery-cicd-and-repository-automation)).

## Contents

- [Rules](#rules)
- [When](#when)
- [Y0. Start or resume](#y0-start-or-resume)
- [Y1. Policy values](#y1-policy-values)
- [Y2. Final rule pages](#y2-final-rule-pages)
- [Y3. File layouts](#y3-file-layouts)
- [Y4. Rule changes](#y4-rule-changes)
- [Y5. Tests, docs and gate](#y5-tests-docs-and-gate)
- [Stop points](#stop-points)
- [Related](#related)

## Rules

[AGENTS.md](../../AGENTS.md) applies in full. Above all:

- Every value and rule comes from a document of the Centers for Medicare & Medicaid Services (CMS), the Federal Register, the Code of Federal Regulations or a statute, read during the work, with its address and the day it was read. Never carry last year's value forward, estimate one, or take one from memory or a news article.
- What is not published yet stays missing. Without a value, Breaking B says the amount is unavailable, which is correct; a guessed one is not.
- Add entries for YEAR; never change or remove an earlier year's, which still price past dates.
- Commit no Current Procedural Terminology (CPT) codes or descriptions, accept no license terms, and never push.

## When

CMS publishes over several weeks, so expect to run this more than once:

| Published | What it has | Past dates |
| --- | --- | --- |
| Before October | The inpatient (IPPS) final rule, for the wage index | Fiscal year 2027's was used for calendar year 2027 |
| November | The physician fee schedule final rule, and the hospital outpatient (OPPS) and ambulatory surgical center (ASC) final rule | OPPS/ASC: 2025-11-25 and 2026-11-06 |
| Mid-November | The Part B deductible, and the inpatient deductible, which caps an outpatient copayment | 2025-11-19 and 2026-11-19 |
| December | Corrected addenda, the first quarter's files, and CMS's change requests with the claims processing instructions |  |
| January of YEAR | The laboratory rate per mile | 2026-01-08 |

## Y0. Start or resume

1. Read `progress.md` in this folder, if there is one. If it is for YEAR, continue from it. If it is for an earlier year, start a new one. It is a local, gitignored log: the year, each step's state, sources read, and questions for the maintainer.
2. Check that the working tree has no unexplained changes and the build passes.
3. Run `node scripts/build/check-yearly.mjs YEAR-01-01`. It lists the missing values and pages. It cannot see layout or rule changes (Y3 and Y4).

## Y1. Policy values

In [`data/rules/policy.json`](../../data/rules/policy.json), add an entry for each value below, from January 1 of YEAR until January 1 of the next year, with its source. Give a `published` date where the source came out after people could price from it, as for the deductible.

The first two also load by themselves ([ADR 0078](../../docs/adr/0078-yearly-values-from-documents.md)), so the check does not list them. Add them for instances first started after CMS's list no longer shows the document. Check on the Data page of a running instance that both loaded; if one was held, its wording changed: fix the patterns in its definition.

| Value | What it is | Where to find it |
| --- | --- | --- |
| `clfs-mileage-rate` | The laboratory travel allowance's rate per mile | CMS's Medicare Learning Network article or transmittal on travel allowance fees for collection of specimens, usually published in January |
| `deductible` | The yearly Part B deductible | The Federal Register notice of Part B premiums and deductible |
| `opps-copayment-cap` | The most a patient pays for one outpatient service: the inpatient deductible | CMS's Medicare Learning Network article on the year's deductible, coinsurance and premium rates |
| `opps-remedy-offset` | The factor on outpatient payments that recovers the 340B remedy | The final rule's addendum B notes |
| `opps-reporting-ratio` | The factor for a hospital that missed quality reporting | The OPPS/ASC final rule |
| `opps-wage-index-cap` | The lowest share of last year's wage index a hospital can get | The OPPS/ASC final rule |

The check also lists any other value whose end date falls in YEAR. An entry without an end date stays in force until its source changes: compare each one with its source, and if it changed, end it and add the new one.

## Y2. Final rule pages

CMS gives each year's final rule a page of its own. Find it from CMS's regulation lists, open it, and add it to `landingPages`, keeping the earlier years':

| Page | Sources |
| --- | --- |
| OPPS/ASC final rule, hospital outpatient page | `opps-drug-costs`, `opps-hospitals`, `opps-rule` |
| Hospital outpatient annual policy files for YEAR | `opps-wage-index` |
| OPPS/ASC final rule, ASC page | `asc-rule`, `asc-wage-index` |
| IPPS final rule home page for fiscal year YEAR | `ipps-wage-index` |

Raise each definition's `version`, and add the OPPS/ASC rule's number and year to `RULE_YEARS` in `scripts/build/check-yearly.mjs`.

## Y3. File layouts

For every source in [`data/sources/`](../../data/sources), check that CMS lists a file for YEAR and that the definition finds and reads it:

1. The link text still matches, and the link leads to the file.
2. The file's names, columns and units are the ones the mapping expects. CMS changes them in some years; 2027 changed the physician, hospital impact and COVID-19 vaccine administration files.
3. For a changed layout, add a mapping for dates from YEAR and end the old one with `absentFrom` and `absentBefore`, as those sources do. Test it with a made-up file in the new layout.
4. Update [`scripts/dev/licensed-files.tsv`](../../scripts/dev/licensed-files.tsv) and the tests that read those files. Files behind a license page are a [stop point](#stop-points) unless the maintainer has accepted the terms shown.

A source without a file for YEAR yet goes to [open items](../../docs/open-items.md), with the date checked.

## Y4. Rule changes

Nothing can check this part automatically. For each payment system in [`docs/payment-systems/`](../../docs/payment-systems/README.md):

1. Read the final rule's sections that change how Part B is paid, not only its summary, and CMS's change requests that implement them. Read the law for provisions with an end date, such as temporary add-on payments and the work floor.
2. Compare them with the system's document, its rules in [`data/rules/rules.json`](../../data/rules/rules.json) and its code. List each difference in `progress.md`: what changed, from when, its source, and whether it changes a price.
3. Build each change that alters a price, effective from its date, as a step in the math. Check how it combines with the other adjustments, and what it does to the patient's share.
4. If a change cannot be built in time, or its source is unclear, add it to the system's `MethodChanges` as not implemented, so dates from then on are not priced by the old method, and record it in open items and [known limitations](../../docs/known-limitations.md).
5. Check CMS's [list of Medicare contractors](https://www.cms.gov/medicare/medicare-contracting/medicare-administrative-contractors/who-are-the-macs). If a jurisdiction changed hands, update the names in [`MedicareContractors.cs`](../../src/BreakingB.Pricing/Contract/MedicareContractors.cs) with the date you read it.
6. Record decisions in an architecture decision record (ADR), as [0053](../../docs/adr/0053-opps-2027.md) and [0054](../../docs/adr/0054-asc-2027.md) do for 2027.

## Y5. Tests, docs and gate

1. **Tests.** A test for each changed rule, on the last day before it and the first day of it. Expected amounts come from CMS's published amounts or a worked CMS formula with its citation, never from Breaking B's own output. Extend the accuracy tests to YEAR where CMS has published amounts.
2. **Docs.** The payment system documents, the README's statement of the years built in, known limitations, open items and this spec, if a step or a source changed. Run `make docs`, and `make screenshots` if the interface changed.
3. **Gate.** `node scripts/build/check-yearly.mjs YEAR-01-01` passes, or everything it lists is recorded as unpublished; `make check` passes; an independent review that did not write the changes compares every new value and rule with its source, and its findings are fixed.
4. **Commit** locally with Conventional Commits, such as `feat: price YEAR hospital outpatient services`. Finish with a summary for the maintainer: what was added, what CMS has not published, what is not priced, and what to check in January.

The maintainer then reviews, runs the host test, pushes and publishes a release. Installations get the new values and rules only by upgrading to it.

## Stop points

Stop and ask the maintainer when:

- a file or page needs license terms accepted;
- two official sources disagree, or a rule can be read two ways that give different prices;
- a change needs a new payment system, dataset or paid service.

## Related

- [Starter prompt](starter-prompt.md)
- [How specs are run](../README.md)
- [Data pipeline](../../docs/data-pipeline.md)
- [Spec 2, section 4: payment systems](../02-application/spec.md#4-payment-systems)
