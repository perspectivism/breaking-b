# 0078: Two yearly values load from the documents that set them

- **Status:** Accepted
- **Date:** 2026-12-29
- **Affected scope:** ADJ-07, PS-CLFS, ING-02, ING-11, ING-13, CI-11

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

The Part B deductible and the rate per mile of the laboratory travel allowance change every year. Neither is in a data file: the Centers for Medicare & Medicaid Services (CMS) states the deductible in a Federal Register notice each fall, and the rate per mile in a transmittal, usually in January. Both were entries in `data/rules/policy.json`, so an instance had a new year's value only after someone added it, released it and upgraded.

## Considered options

1. **Keep adding them by hand each year.**
2. **Read each value from the document that sets it, in the scheduled check, with fixed patterns.**
3. **Have a model read the documents.** AI output is never the source of an amount.

## Decision outcome

Option 2, decided by the maintainer. The two are datasets, `part-b-deductible` and `lab-travel-rate`, with the checks, approval, rollback and provenance of any other. There is nothing new to press: the scheduled check and **Check now** cover them.

- **Where they are found.** The notice, by its title through the Federal Register's public interface; its text is read from `www.govinfo.gov`, the Government Publishing Office's site, because `federalregister.gov` turns programs away from its own pages. The transmittal, by its subject in CMS's list for the year, then its Portable Document Format (PDF) file.
- **How they are read.** `format: words` gives each field a pattern for the sentence that states it. Every place that matches must state the same value, and the document must state the year its listing names. Tried on 2026-12-29 on the 20 deductible notices for 2008 to 2027 and the 11 travel transmittals for 2017 to 2026, the patterns read every one.
- **What holds one for an Admin.** A sentence not found or stating two values; a rate per mile that is not the sum of its two parts, to the cent they are rounded by; a deductible not in whole dollars; a value other than the one built in for that year; or a change of more than 25 percent a year. From one year to the next, the deductible moved at most 15 percent and the rate at most 7 in those documents.
- **Built-in values stay, and come first.** They price a new instance before its first check. A loaded value serves only the years that have none, and an estimate cites the document it came from.
- **What is kept.** Only the sentences read are archived, since a transmittal can quote Current Procedural Terminology (CPT) codes.
- **The yearly reminder** no longer counts either value as missing.

### Consequences

- Good: an instance prices a new year with these two values without an upgrade.
- Good: a reworded document is held, never guessed at.
- Bad: CMS's list shows the newest 25 transmittals, and its rules for robots close the filtered list. A transmittal is found while it is among those 25; daily checks see it in time, but an instance first started weeks later has the rate only once a release builds it in. The yearly update still adds both values for that reason.
- Bad: the four yearly hospital outpatient values are still added by hand.

## Related

- [Data pipeline: source definitions](../data-pipeline.md#source-definitions)
- [Laboratory travel allowance](../payment-systems/clinical-lab.md#how-breaking-b-prices-it)
- [Yearly update](../development.md#yearly-update)
- [Decision 0043: data catalog discovery](0043-catalog-discovery.md)
