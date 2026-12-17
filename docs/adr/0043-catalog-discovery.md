# 0043: Provider type from the rendering provider's taxonomy, through CMS's data catalog

- **Status:** Accepted
- **Date:** 2026-12-13
- **Affected scope:** EDI-01, EDI-06, ADJ-01, ING-01, ING-02, BULK-01; F1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

EDI-01 asks a bulk job to price an 837 professional claim (837P) line by its rendering provider's type, so that a nurse practitioner's line gets the physician fee schedule's lower amount. The claim gives the rendering provider's taxonomy, not a Medicare provider type. Centers for Medicare & Medicaid Services (CMS) publishes the Medicare Provider and Supplier Taxonomy Crosswalk, which lists the taxonomy codes for each Medicare specialty code, and chapter 26 of the Claims Processing Manual says which specialty codes are physicians and which other practitioners ([sources S11 to S13 and S25](../bulk-and-edi.md#sources-and-field-rules)).

Two constraints shape the answer. The taxonomy codes are the National Uniform Claim Committee (NUCC) code set, which the American Medical Association (AMA) copyrights; NUCC's site says commercial products need a license (nucc.org, read 2026-12-13). And the crosswalk's page on `data.cms.gov` is a JavaScript application with no file links, so the landing-page discovery every other source uses finds nothing; the site lists every dataset release in its Data Catalog Vocabulary (DCAT) catalog, `https://data.cms.gov/data.json` (DCAT-US 3.0, 18 megabytes (MB) on 2026-12-13).

## Considered options

1. **Load the crosswalk at run time through the DCAT catalog; map a taxonomy to a type only when every row agrees.**
2. **Commit a table of the taxonomy codes Breaking B needs.** It would put NUCC's codes in the repository, which the maintainer declined.
3. **Read the billing provider's taxonomy too.** No source says it stands for the rendering provider's, and a group's billing taxonomy says nothing about who performed a service.
4. **Read the data.cms.gov application programming interface (API) for the dataset.** Its address is not linked from a page Breaking B reads, and its paging and schema would be a second reader for one dataset.

## Decision outcome

Option 1, chosen by the maintainer on 2026-12-13.

- **Discovery.** A source definition with `catalog: dcat` reads its landing page as a DCAT catalog in JavaScript Object Notation (JSON), at most 64 MB, served as `application/json`. Each dataset entry whose whole title matches the definition's link pattern is a release; its one comma-separated values (CSV) distribution's `downloadURL` is the file, on the definition's host, and `modified` is its publication date. An entry with no CSV distribution, or several, is skipped. A catalog source has no release or license pages and no ZIP archives; `data.cms.gov` joins the allowed hosts, under CMS's public domain statement.
- **Dates.** The crosswalk names a month (`2026-08-01`), and CMS posts it again only when it changes, so a release applies from the month its link names until a later release (`linkMonthOnward`).
- **Reading.** The specialty code, provider or supplier type and taxonomy code are loaded; the description is ignored. A footnote mark such as `[3]` is dropped, and codes 1 to 9, written without their leading zero before 2024, get it back.
- **Mapping.** A taxonomy gives a provider type only when every row the crosswalk has for it on the date of service maps to the same supported type: physician for the specialty codes of section 10.8.2 (except 70, a clinic or group, and E1 and E2, listed there but described in 10.8.3), and certified nurse-midwife, nurse practitioner, clinical psychologist, clinical social worker, clinical nurse specialist, physician assistant, marriage and family therapist or mental health counselor for those of section 10.8.3. Otherwise, including a psychologist billing independently (62), whose payment Breaking B does not model, the line keeps the physician default.
- **Claims.** `PRV*PE*PXC` after the rendering provider's `NM1*82` is read for the claim (2310B) or a line (2420A), whose own takes precedence (S11, S13). The taxonomy is used at intake and never kept; the line keeps the provider type, which review edits preserve and the JSON results show. A claim opened as a worksheet takes the provider type only when every line has the same one.
- **Licensing.** No taxonomy code is committed: tests use made-up codes such as `SYN-NP-1`. The crosswalk file is not offered for download (`mayServeFile: false`), and whether a deployment's use fits NUCC's terms is the operator's responsibility ([data licensing](../data-licensing.md#terms-of-each-source)). Since [decision 0047](0047-license-checklist.md), the crosswalk loads only once an Admin confirms Breaking B's NUCC notice.

### Consequences

- Good: 837P lines of nurse practitioners, physician assistants and the other practitioners paid a share of the fee schedule amount are priced as such, from CMS's own crosswalk, without NUCC's codes in the repository.
- Good: the DCAT catalog reader serves any other `data.cms.gov` dataset with CSV releases.
- Bad: a taxonomy listed for several types, or for one Breaking B does not price by, is priced as a physician's, with nothing on the line to say why.
- Bad: each catalog check downloads and parses an 18 MB file from outside the deployment ([threat model](../security/threat-model.md)).
- Bad: the operator carries the NUCC terms question ([open item 86](../open-items.md#decisions)), confirming it on the license checklist ([decision 0047](0047-license-checklist.md)).

## Related

- [Decision 0010: In-house EDI reader](0010-edi-parser.md)
- [Decision 0027: Claim locations](0027-claim-locations.md)
- [Bulk pricing and EDI](../bulk-and-edi.md#837p-files)
- [Data pipeline](../data-pipeline.md#source-definitions)
- [Data licensing](../data-licensing.md#terms-of-each-source)
