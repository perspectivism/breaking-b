# 0047: One license checklist for CPT, dental and contractor content

- **Status:** Accepted
- **Date:** 2026-12-16
- **Affected scope:** ADM-10, CPT-04, CPT-06, CPT-10, CPT-11, CPT-12, EDI-01, PS-09; F1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

Three kinds of code content in the files Breaking B reads belong to others:

- **Current Procedural Terminology (CPT) codes** belong to the American Medical Association (AMA). The Centers for Medicare & Medicaid Services (CMS) shows the AMA's terms on a license page, which an Admin accepts on the CPT content page ([CPT-04]).
- **Dental codes** belong to the American Dental Association (ADA). These are the Code on Dental Procedures and Nomenclature (CDT) codes, which start with D. The relative value (RVU) files and Addendum B state the ADA's copyright on them. CMS's license page for the RVU27A file shows only the AMA's terms (read 2026-12-16). The ADA publishes no license terms to accept online; it licenses CDT by agreement ([CDT](https://www.ada.org/publications/cdt), read 2026-12-16). Breaking B had stored dental codes as Level II ([open item 51](../open-items.md)).
- **CPT rows in a Medicare contractor's files.** First Coast links its fee files directly, and its terms of use are the only terms it shows. Breaking B dropped their Level I rows ([decision 0037](0037-contractor-fees.md), [open item 63](../open-items.md)).

Accepting a license also took effect only at each dataset's next scheduled check, up to an hour later ([decision 0046](0046-level-one-rows-of-directly-linked-files.md)).

The maintainer asked for dental content to be handled as CPT content is: loaded and used only after an Admin accepts, never committed. They also asked for First Coast's CPT rows to be priced once its terms are accepted, and for one list of checkboxes that accepts every license and loads the data.

## Considered options

1. **One checklist of licenses: the AMA license, an ADA notice the Admin confirms, and each contractor's terms. Accepting asks ingestion to load what they add at once.**
2. **Separate pages for each license.** This is more to find and more steps for a new instance.
3. **Keep dental codes as Level II, and contractor CPT rows dropped.** This uses the ADA's codes and descriptions without any confirmation, and leaves CPT codes unpriced from contractor files.

## Decision outcome

Chosen: option 1, because one page and one button cover every license, and no license content enters without an Admin's confirmation.

- **Checklist.** The Licenses page lists each license with its text, its source and its statements as checkboxes, none ticked. **Accept selected and load data** accepts every license whose statements are all ticked. It also saves the channels that serve CPT content, and asks to load the current year. Each acceptance records who accepted, when, which text and which statements; each license can be withdrawn on its own. First-run setup ends on this page.
- **ADA notice.** With no terms to show, Breaking B shows its own notice: CMS's files state the ADA's copyright, the ADA licenses CDT by agreement, and confirming covers this instance's users, MCP clients and AI services. Two statements confirm that the Admin has read the notice and that a license from the ADA is held. A change to the notice needs confirming again: the view `release.dental_content`, which pricing, search, AI features and ingestion all read, names the notice's checksum, so a new notice needs a migration, and a test fails until one is written.
- **Dental content.** Without the confirmation, dental rows are dropped as files are read. Filtered copies leave them out, and a dental code on a line is refused with `dental_content_disabled`. With it, dental rows load in every dataset. Their descriptions load from the RVU files' description column into `ref.dental_description`, for search and AI explanations. Dental content then goes wherever other codes go, AI included, as the maintainer asked. Withdrawing deletes web lookup findings for dental codes at once, and asks ingestion to delete dental rows from every code column, descriptions, cached AI explanations and the filtered copies that hold them. Originals archived under the AMA license keep CMS's dental rows as published; they are read without them, and served as downloads only once their dental rows are counted as none or the confirmation is given again. Pricing takes the change at its next refresh rather than at the next bundle. Data loaded before this decision is cleaned the same way when the migration runs.
- **Dental amounts.** Every dental row of the RVU files has status R, I or N and no relative values, and the national payment amount files have no dental row. CMS's layout says a covered status R service is contractor priced. So a status R row without relative values, dental or not, is left to the contractor and is never shown at 0.00. Addendum B and the ASC addenda publish rates for dental procedures, which price as their other rows do.
- **Contractor terms as a license.** A definition with `terms.license` records its terms page's text as that contractor's license. Its CPT rows load once an Admin accepts that text and the AMA license holds; the checklist refuses the terms without the AMA license. Withdrawing the terms asks ingestion to delete the contractor's CPT rows and the archived originals. Accepting them again loads the files again, as [decision 0046](0046-level-one-rows-of-directly-linked-files.md) does. While a terms or license page cannot be read, a file read again from the archive uses the text last read there, so an outage does not drop its rows.
- **Removal reads every code column.** Removing CPT, dental or a contractor's content deletes a row whose value in any code or modifier column the load targets declare is covered, as loading drops it; a text column whose name only resembles one, such as a modifier indicator, is never read.
- **Loading again.** A published release is downloaded again when the ADA license changes what its rows keep, or when its archived copy was removed with dental rows. A held release is left for its Admin. A file archived unfiltered under a license, because it could not be filtered, is marked so that it is never served and a removal deletes it.
- **No load outruns a withdrawal.** Publishing checks again, under the lock a removal takes, that the licenses the rows were read under still hold; if one was withdrawn meanwhile, the release is held as unlicensed and the next check reads it again.
- **Provider taxonomy codes (added 2026-12-17).** CMS's taxonomy crosswalk lists the National Uniform Claim Committee's (NUCC) Health Care Provider Taxonomy codes, which the AMA copyrights. NUCC's comma-separated values (CSV) page says commercial use needs a license requested from NUCC (read 2026-12-17), and shows no terms to accept. So, as for dental codes, Breaking B shows its own notice, pinned by checksum in the view `release.taxonomy_content`. The `provider-taxonomy` definition must say `requiresLicense: nucc`, so an Admin's edit or a mapping pack cannot drop it; the dataset is not listed, downloaded or loaded until an Admin confirms the notice, and bulk jobs read a rendering provider's taxonomy only while it holds. Withdrawing it asks ingestion to delete the crosswalk's rows and archived files, after any load in progress ends; confirming it again downloads them again. The maintainer chose this on 2026-12-17 ([open item 86](../open-items.md)). Links to NUCC use the host `nucc.org`: that day the same address with `www.` redirected to an unrelated site, and a test keeps that host out of the repository.
- **Revisions are compared with their own earlier revision.** A revision that a license lets in is validated against the revision of the same release in use, not against the whole a part belongs to, and the other parts of its whole do not count as replacing it. A baseline with no rows in a table, such as one whose rows a removal deleted, has nothing to compare. A revision that reads again only files an earlier revision had corrects nothing, so it is not held for dates a later release has since taken.
- **A license CMS shows for one dataset (added 2026-12-17).** A license page can show a text other than the AMA license, such as CMS's joint license for CPT and the National Uniform Billing Committee (NUBC) Official UB-04 Specifications, which the American Hospital Association (AHA) copyrights, on the outpatient code editor files. A definition with `terms.ownLicense` keeps it under the dataset's id, even where the same words are kept as the AMA's, and the checklist lists it as its own license, which needs no other and is withdrawn on its own as a contractor's terms are ([decision 0049](0049-outpatient-code-editor.md)). The `ioce` definition must say `terms.ownLicense`, so an Admin's edit cannot turn its license into the AMA's.
- **At once.** Each acceptance asks ingestion, through the request queue the autoscaler watches, to check the datasets checked under other licenses. The ingest job that carries out requests every minute does it then, rather than at the next hourly check.

### Consequences

- Good: one page, one button, and the year's data loads with what the licenses add.
- Good: CPT and dental content follow the same rules: none without an Admin's confirmation, all of it removed on withdrawal.
- Good: a status R service without relative values is no longer shown at 0.00 as CMS's amount.
- Bad: the ADA and NUCC notices are Breaking B's own text. Whether the Admin's license or use is covered is between them and the ADA or NUCC.
- Bad: without the NUCC confirmation, an 837P line is priced as the request's provider type, a physician unless given, whatever its rendering provider's taxonomy.
- Bad: no CMS source gives a dental code a physician fee schedule amount; one is shown only from a contractor's fees or a rate the user supplies.

## Related

- [Data licensing](../data-licensing.md)
- [Contractor fees](../payment-systems/contractor-fees.md)
- [Physician fee schedule](../payment-systems/physician-fee-schedule.md)
- [Open items](../open-items.md)

[ADM-10]: ../../specs/02-application/spec.md#11-administration
[CPT-04]: ../../specs/02-application/spec.md#62-cpt-content-modes-licensed
[CPT-06]: ../../specs/02-application/spec.md#62-cpt-content-modes-licensed
[CPT-10]: ../../specs/02-application/spec.md#62-cpt-content-modes-licensed
[CPT-11]: ../../specs/02-application/spec.md#62-cpt-content-modes-licensed
[CPT-12]: ../../specs/02-application/spec.md#62-cpt-content-modes-licensed
[PS-09]: ../../specs/02-application/spec.md#5-payment-systems
