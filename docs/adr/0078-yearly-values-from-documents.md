# 0078: Two yearly values load from the documents that set them

- **Status:** Accepted
- **Date:** 2026-12-29
- **Affected scope:** ADJ-06, PS-CLFS, ING-02, ING-11, ING-13, CI-11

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
- **How they are read.** `format: words` gives each field a pattern for the sentence that states it. Every place that matches must state the same value, and the document must state the year its listing names. An amount is compared as a number, so $301 and $301.00 agree. Tried on 2026-12-29 on the 20 deductible notices for 2008 to 2027 and the 11 travel transmittals for 2017 to 2026, the patterns read every one.
- **What holds one for an Admin.** A sentence not found or stating two values; a rate per mile that is not the sum of its two parts, to the cent they are rounded by; a deductible not in whole dollars; a value other than the one built in for that year; or a change of more than 25 percent a year. From one year to the next, the deductible moved at most 15 percent and the rate at most 7 in those documents.
- **Loaded values come first.** A loaded value is used on the days it covers, and an estimate cites the document it was read from. The built-in values stay for the days no loaded one covers, so a new instance prices before its first check.
- **What is kept.** Of the transmittal, which can quote Current Procedural Terminology (CPT) codes, only the sentences read are archived. The notice, which has no codes, is archived whole.
- **What says that a year's document was missed.** A document under a new title is not found, which looks like one not published yet. `expectedBy` in the definition is the day a year's document is out: December 1 of the year before for the deductible (`expectedYearBefore`), whose last three notices came out in the middle of November, and April 1 for the rate per mile, whose transmittal for 2021 came out on March 9. From then on, **Sources** and **Status** say that none was found, that an Admin took it out of use, or that it waits because automatic downloads are off, unless a built-in value covers the year. They say so at once when CMS's list has a row with the transmittal's subject that Breaking B cannot read.
- **The yearly reminder** no longer counts either value as missing.

### Consequences

- Good: an instance prices a new year with these two values without an upgrade.
- Good: a reworded document is held, never guessed at, and one that is not found is reported once it is due.
- Bad: CMS's list shows the newest 25 transmittals, and its rules for robots close the filtered list. A transmittal is found while it is among those 25; daily checks see it in time, but an instance first started weeks later has the rate only once a release builds it in. The yearly update still adds both values for that reason.
- Bad: the four yearly hospital outpatient values are still added by hand.

## Related

- [Data pipeline: source definitions](../data-pipeline.md#source-definitions)
- [Laboratory travel allowance](../payment-systems/clinical-lab.md#how-breaking-b-prices-it)
- [Yearly update](../development.md#yearly-update)
- [Decision 0043: data catalog discovery](0043-catalog-discovery.md)
