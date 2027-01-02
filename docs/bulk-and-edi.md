# Bulk pricing and EDI

Breaking B prices many claims at once from a comma-separated values (CSV) file, an electronic data interchange (EDI) 837 professional claim file (837P), or an 837 institutional claim file (837I) of hospital outpatient claims. Each file becomes a bulk job: it is read once, reviewed, priced by a worker in the background, and its results are downloaded. An 835 remittance advice attached to an 837 job is compared with the job's estimates ([payment reconciliation](#payment-reconciliation)). Bulk jobs need the User or Admin role, or the Batch client application role for programs.

HCPCS is the Healthcare Common Procedure Coding System. CMS is the Centers for Medicare & Medicaid Services.

## Contents

- [Adding a file](#adding-a-file)
- [CSV files](#csv-files)
- [837P files](#837p-files)
- [837I files](#837i-files)
- [Claim frequency](#claim-frequency)
- [835 remittance files](#835-remittance-files)
- [Sources and field rules](#sources-and-field-rules)
- [Facility and non-facility rates](#facility-and-non-facility-rates)
- [Which ZIP code prices a line](#which-zip-code-prices-a-line)
- [Claims linked in a file](#claims-linked-in-a-file)
- [Review](#review)
- [Results and downloads](#results-and-downloads)
- [Payment reconciliation](#payment-reconciliation)
- [Limits](#limits)
- [Privacy](#privacy)
- [Related](#related)

## Adding a file

In the web app, open **Bulk jobs** in the header. The page does two things:

- **Estimate what Medicare should pay:** drop one claim file there or use **Choose claim file**. Breaking B tells a CSV file from an 837 file, and an 837P file from an 837I file, by its content. **See an example CSV file** opens an example to download and fill in ([CSV files](#csv-files)). **Use earlier rates when Medicare hasn’t published new ones yet** (off by default) estimates a line whose date of service has no rates with the latest rates before that date, and marks it, or says why those rates give it no amount; with it off, that line gets no estimate. A file still being added goes on if you open another page, and is there, or the reason it was refused, when you come back.
- **Check what Medicare paid:** once a payment arrives, add the claim files whose claims it pays and its 835 file ([payment reconciliation](#payment-reconciliation)).

![The two choices on the Bulk jobs page: Estimate what Medicare should pay, with the earlier-rates checkbox and what it does, and Choose claim file; and Check what Medicare paid, with two claim files and a payment file added, whether the clinicians are qualifying Alternative Payment Model participants, and Compare payments.](screenshots/bulk-jobs.png)

A job moves through these states:

| State | Meaning |
| --- | --- |
| Reading (`validating`) | The file is being streamed and checked. Its pricing inputs are stored as they are read, and deleted if the file is refused or the upload stops |
| Refused (`rejected`) | The file could not be read; the message says why and what to add instead, such as for an Excel workbook, a PDF, columns not separated by commas, a file that is cut off or an EDI report about claims. Nothing from it is kept |
| Ready for review (`review`) | Read. Flagged claims can be edited before **Price all** |
| Waiting to price (`queued`), Pricing (`running`) | A worker prices the claims; the page updates every 5 seconds |
| Complete (`complete`) | The summary, the results and the downloads are ready |
| Failed (`failed`) | Pricing failed after its retries; the message says why |
| Gone | Deleted at the end of retention or by **Delete job**. There is no `expired` state: the job and its links answer 404 at once, and its rows are removed within minutes ([ADR 0009](adr/0009-upload-privacy.md#other-handling)) |

Each file chooser offers its own kind by name: CSV and 837 files for an estimate, 837 files for the claims sent, 835 files for a payment, and the names either kind of EDI file often has (`.txt`, `.dat`, `.edi`, `.x12`). A file with another name can be dropped on the page or chosen under the browser's **All files**; a phone or tablet has no such choice, so there every file is offered. Every file is read by its content.

Over the Representational State Transfer (REST) application programming interface (API), `POST /api/v1/jobs` takes the file as the request body; `priceAll=true` skips review, except for an 837I file with CCNs to confirm ([REST API](api.md#bulk-jobs)). The body declares `application/edi-x12`, `application/octet-stream`, `text/csv` or `text/plain`, and is read by its content whichever it declares. Other media types and compressed bodies (any `Content-Encoding`) are refused with status 415; nothing is ever decompressed.

## CSV files

One row per service line, with the column names in the first row. Rows with the same claim are priced together, as one encounter, and numbered in row order; without a claim column, or with none in the row, each row is its own claim. A claim's rows must be next to each other. Columns are matched by name, ignoring case, punctuation and extra spaces; every other column is ignored and never kept. Values follow the worksheet's rules (code, modifiers, units, charge, ZIP code and state); a claim with a value outside them is skipped with its row and the rule.

| Input | Column names |
| --- | --- |
| Charge | `billed`, `billed amount`, `charge`, `charges`, `submitted charge` |
| Claim | `claim`, `claim control number`, `claim id`, `claim number` |
| Code (required) | `code`, `cpt`, `cpt code`, `cpt/hcpcs`, `cpt/hcpcs code`, `hcpcs`, `hcpcs code`, `hcpcs/cpt`, `hcpcs/cpt code`, `proc code`, `procedure`, `procedure code` |
| Date of service (required) | `date`, `date of service`, `dateofservice`, `dos`, `service date` |
| Modifiers | `mod`, `mod 1` to `mod 4`, `mod1` to `mod4`, `modifier`, `modifier 1` to `modifier 4`, `modifier1` to `modifier4`, `modifiers`; at most four columns, or one with modifiers separated by spaces |
| State | `state` |
| Units | `qty`, `quantity`, `unit`, `units` |
| ZIP code | `postal code`, `zip`, `zip code`, `zipcode` |

A charge or a number of units can have thousands separators where they belong, as in `$1,090.00` (in quotation marks, as any value with a comma); a comma anywhere else, as in `12,50`, skips the claim, since the amount meant is not certain.

Dates are `YYYY-MM-DD`, `MM/DD/YYYY`, `M/D/YYYY` or `YYYYMMDD`. The ZIP column is the ZIP code that prices the line, as in the worksheet. When it is in another state than the state column's, the estimate is for the ZIP code and its reason says so (`zip_state_differs`). Rows may end as Windows, Linux or older Mac programs end them.

**Spreadsheets.** A spreadsheet app that opens a CSV file directly may drop a ZIP code's leading zero or read a code as a number. Import a downloaded CSV instead, with the code, modifier and ZIP code columns set to text. The JavaScript Object Notation (JSON) downloads keep codes, modifiers and ZIP codes as strings.

## 837P files

**Compatibility.**

- Reads the 837 professional claim of implementation `005010X222A1`, the one CMS's companion guides name for Medicare ([S1](#sources-and-field-rules)). 837I files are [read too](#837i-files). An 835 remittance file uploaded as a job is refused with a message: it is [attached](#payment-reconciliation) to the job of the 837 file it answers.
- Reads only the fields [listed below](#field-rules); everything else is skipped and never kept.
- One functional group per interchange, as Medicare requires (S1). An upload can hold several interchanges one after another, in one file or, as when **Check what Medicare paid** sends several claim files, in several: each is checked on its own, claims are numbered through all of them, and from the second file on, positions and refusals name the file, such as "file 2, claim 3". A file that a program wrapped at a fixed width is read as if it were not. The page sends each file's size with the upload to tell where one ends; a program that sends none has each interchange counted as a file ([API](api.md#bulk-jobs)). One unusable file refuses them all, the limits hold for all of them together, and 837P and 837I claims do not mix ([ADR 0070](adr/0070-payment-check.md)).
- Prices Level II HCPCS lines with the payment systems this release supports. Lines with Current Procedural Terminology (CPT, HCPCS Level I) codes need licensed CPT content enabled by an Admin ([data licensing](data-licensing.md#cpt-content)); otherwise they are flagged.
- **Provider type.** The rendering provider's taxonomy, given for the claim or for a line, sets the line's provider type for physician fee schedule pricing, such as a nurse practitioner's lower amount. CMS's [taxonomy crosswalk](reference/dataset-inventory.md#provider-taxonomy) for the date of service, loaded only while an Admin confirms Breaking B's notice about National Uniform Claim Committee (NUCC) taxonomy codes ([data licensing](data-licensing.md#licenses-page)), gives the taxonomy's Medicare specialty codes, and chapter 26 of the Claims Processing Manual gives the type each code bills as ([S12, S25](#sources-and-field-rules)). A taxonomy the crosswalk does not list, lists for more than one type, or lists for a specialty Breaking B does not price by, such as a psychologist billing independently, leaves the line priced as a physician's. The billing provider's taxonomy is not used: no source says it stands for the rendering provider's. The provider type is set when the file is read, from the crosswalk loaded then. The taxonomy is not kept; the provider type is, in the line's `input` in the JSON results, and a claim opened as a worksheet takes it when every line has the same one; otherwise a warning first says which line was priced as which. The same goes for the setting an 837P place of service sets.
- Not read, so never used: diagnoses, the rendering provider's identifier, and national drug code quantities (drug lines use the HCPCS units).

**Who pays.** Breaking B prices Original Medicare. The subscriber's claim filing indicator (`SBR09`) is `MB` or `MA` for it (S1 Table 14): a claim that gives another value, such as a commercial insurer's or a Medicare Advantage plan's in a practice's export, is skipped with that reason, and one that gives none is read as Medicare's. A claim for a dependent (under a patient level, `HL03` `23`) is never Medicare's, for which the subscriber is always the patient (S1 Table 6): it is skipped as its subscriber's insurer's. One that names Medicare as the payer all the same is skipped to be corrected. Claims for other insurers are counted apart, since nothing in them needs a correction. A claim Medicare pays second (`SBR01` `S` or `T`) is priced, with a label: the estimate is what Medicare pays when it pays first.

**Claims that cannot be priced.** A claim with no service lines, more than 50 lines, a line without a professional service, a code or modifier of the wrong shape, a malformed charge, unit count or date (including a range whose first date is after its second), units counted other than as units or minutes, a line without a date of service, a claim that is not an original claim ([below](#claim-frequency)), or a service facility or pickup address without a usable ZIP code is skipped and listed with its position and reason; the rest of the file continues. Anesthesia is [priced from its minutes](payment-systems/anesthesia.md). A line counting minutes for a code Medicare does not pay by the minute, or an anesthesia line that does not count minutes, is flagged and stays unpriced until review changes the code to one its count fits: minutes are never priced as units, nor units as minutes. A line counting days or giving a HIPPS rate code (below) stays unpriced whatever is edited in review. An unpriced line is still on the claim: a rule that asks only whether the claim has a line, such as the line for the amount given that a discarded drug amount needs ([drugs](payment-systems/part-b-drugs.md#units-and-discarded-drugs)), counts it.

**Out of scope.** Breaking B is not an EDI validator or clearinghouse. It does not check full conformance with the Health Insurance Portability and Accountability Act (HIPAA) transaction standards (the Workgroup for Electronic Data Interchange (WEDI) Strategic National Implementation Process (SNIP) levels) and produces no acknowledgment files (999, 277CA). It checks the envelopes, counts and control numbers it needs to read the file safely.

## 837I files

**Compatibility.**

- Reads the 837 institutional claim of implementation `005010X223A2`, the one CMS's companion guide names for Medicare (S9), with the same envelope checks as an 837P file.
- Prices outpatient bills only: type of bill 13x, a hospital's, and 85x, a critical access hospital's. A claim with any other type of bill, inpatient (11x) included, is skipped with its position and a message saying so, until a payment system supports it (EDI-02).
- On a type of bill 85x claim, lines under revenue codes 096x, 097x and 098x are the clinicians' the hospital bills for, priced as such. The others are the hospital's own: equipment, braces and supplies are priced from the DMEPOS fee schedule, or left to the contractor where it sets the price, and the rest is paid at its cost, so it has no estimate, says so, and is not flagged unless its code or a modifier is not in the code set. No CCN is needed, so the job does not wait in review for one ([critical access hospitals](payment-systems/critical-access.md)). The points below on the CCN, the OPPS and the revenue code are about type of bill 13x.
- Every line takes the setting **Hospital outpatient** and the hospital's CMS Certification Number (CCN): the one CMS's outpatient Provider Specific File lists for the billing provider's National Provider Identifier (NPI) on the line's date. Where it lists none or several, the line waits for review and asks for the CCN, unless no rates are loaded for its date and no estimate with earlier rates was asked for; review shows the CCN for every line and can change it. The user confirms a CCN found this way, so the job waits in review even when the upload asks for `priceAll=true`; **Price all** from review confirms it ([ADR 0039](adr/0039-opps-pricing.md)). The NPI itself is never kept.
- The claim's lines are priced together under the hospital outpatient prospective payment system ([OPPS](payment-systems/opps.md)), so packaging spans the claim's dates. A line that cannot be priced, such as one with a modifier the code set does not list, or a Level I line while CPT content is off, withholds the hospital's estimates that depend on it (EDI-07). Such a line could be a comprehensive service, which packages every service on the claim but its exclusions, or an inpatient-only procedure, which leaves every other service on its date unpaid. So the claim's other hospital estimates are withheld, apart from the excluded services, such as drugs with status indicator G, on dates that have neither a held line nor an inpatient-only procedure, since the held line could be the comprehensive service that lets that procedure's date be paid (unless the held line carries modifier CA, which makes one payment for the whole claim), and items the OPPS never pays separately. A code addendum B does not list is left to its own payment system, as when the claim is priced whole. Practitioners' estimates and the hospital's other claims are priced.
- The revenue code is checked and not kept: no rule in this release prices by it. A line with a revenue code and no HCPCS code is an uncoded line. CMS spreads the cost of such a line, where its revenue code has status indicator N, over the claim's separately paid services to work out outlier payments (S17), which this release does not calculate, so no estimate uses it: it is read and left out, the other lines keep their numbers in the file, and it does not count toward the 50 lines. A line counting days, or giving a Health Insurance Prospective Payment System (HIPPS) rate code, is flagged as not priced.
- Not read, so never used: statement dates, condition, occurrence and value codes, diagnoses, attending and other physicians, and national drug code quantities.

**Claims that cannot be priced.** Besides the 837P reasons that apply: a type of bill other than 13x or 85x, or a missing one, a bill that is neither an original bill nor one of a series ([claim frequency](#claim-frequency)), no line with a HCPCS code, a line without an institutional service, a malformed revenue code, a code qualifier other than HCPCS or HIPPS, more than one decimal place in the units, a date range on a line, or a professional service in an institutional claim.

## Claim frequency

Each 837 claim carries a claim frequency code (`CLM05-3`) that says whether it is new or changes a claim sent before. Breaking B prices only original claims, so that a corrected claim is not counted twice and a cancelled one is not counted at all ([S2, S8](#sources-and-field-rules)):

| Code | Meaning | 837P | 837I |
| --- | --- | --- | --- |
| `1` | An original claim, or one bill for the whole course of treatment | Priced | Priced |
| `2`, `3`, `4` | The first, a continuing or the last of a series of bills for one stay or course of treatment | Skipped: Medicare accepts only `1` on an 837P (S2) | Priced |
| `7` | Replaces an earlier claim | Skipped | Skipped |
| `8` | Cancels an earlier claim | Skipped | Skipped |
| `0` | A bill for services Medicare does not cover | Skipped | Skipped |
| Any other, or none | Not a code Breaking B prices | Skipped | Skipped |

The manual says `3` and `4` are not valid on bills paid under a prospective payment system, except skilled nursing facility bills (S8, the consistency edits for institutional claims under section 80.3.2). Breaking B prices them without checking that ([open item 101](open-items.md#decisions)).

A skipped claim is listed in the report with its position and the reason; the rest of the file is priced. Its control number is kept only to match remittances ([payment reconciliation](#payment-reconciliation)) and is not listed. To price a corrected claim, send it as an original claim (code `1`), without the claim it corrects. Breaking B does not change the code itself: only the sender knows whether the original is also in the file.

## 835 remittance files

**Compatibility.**

- Reads the 835 remittance advice of implementation `005010X221A1`, the one CMS's companion guide names for Medicare (S18), with the same envelope checks as an 837 file, except that an interchange may hold several functional groups. A file may hold several interchanges, as clearinghouses send several payments; they are read as one. An 835 file is never a job of its own: it is attached to the job of the 837 file it answers. An 837 file attached as a remittance is refused with a message saying so.
- Reads only the fields [listed below](#835-field-rules). Names, beneficiary identifiers, the payer's claim control number (`CLP07`), provider identifiers, check and trace numbers, line control numbers and every other reference are skipped and never kept.
- Shows claim status codes (`CLP02`) as reported and interprets one: `22`, a payment taken back (S28). No permitted source read gives the others' meanings for Medicare ([open item 83](open-items.md#decisions)).
- Shows group codes, Claim Adjustment Reason Codes (CARCs) and Remittance Advice Remark Codes (RARCs) as reported, with their amounts. CARCs are an X12-maintained code list, so Breaking B ships no descriptions for them, and it interprets only codes a CMS source documents: group PR with reason 1 is the deductible and with reason 2 the coinsurance (S22), reason 253 is sequestration (S23), and group OA with reason 23 is what another insurer's payment took off Medicare's, not what that insurer paid (S21, S27). Remark codes have no descriptions, for the same reason.

**Claims that cannot be used.** A remittance claim with no patient control number of at most 38 characters, a claim status code S19 does not list, a charge, payment or patient responsibility that is not an amount, an adjustment without a two-character group code, a reason code and an amount, a service line without a code qualifier `HC`, `HP`, `N4` or `NU` and a code, a malformed date or service period, no service lines, or more than 449 is skipped and listed in the report with its position and reason. When every claim is skipped, the file is refused, and the message names the first five. A transaction without its total payment (`BPR02`), or a malformed provider-level adjustment, refuses the file.

## Sources and field rules

The reader is Breaking B's own, as [architecture decision record (ADR) 0010](adr/0010-edi-parser.md) records. Every rule it applies comes from one of these public CMS documents, read for this release, and is described here in the project's own words. No X12 implementation guide, data dictionary, schema, code list, sample file or third-party parser was used. Copyright protects expression, not a functional format (17 U.S.C. § 102(b)), and HIPAA adopts these transactions as standards.

The companion guides (S1, S2, S9, S10) are CMS standard guides, each published by a Medicare contractor. CMS lists every contractor's copy on its [companion guide index](https://www.cms.gov/medicare/coding-billing/electronic-billing/medicare-fee-for-service-compainion-guides), which leads to the same guide if a cited copy moves.

| Source | Document |
| --- | --- |
| S1 | [CMS 837P companion guide 10.0](https://www.cgsmedicare.com/pdf/edi/837p_compguide.pdf), August 2026, from Medicare contractor CGS; its tables were also checked in [the same guide, 9.0](http://www.wpshealth.com/resources/files/med_b_837p_companion.pdf), August 2026, from contractor WPS |
| S2 | [Common Electronic Data Interchange (CEDI) 837P companion guide 5.7](https://cedi.wellpointfederal.com/documents/20124/298626/837P_CG_CEDI.pdf/53f5c638-c6c9-7da4-8969-497f16f136c2?t=1673042055965), October 2026, for the durable medical equipment contractors |
| S3 | [CMS Pub. 100-20, Transmittal 704](https://www.cms.gov/Regulations-and-Guidance/Guidance/Transmittals/downloads/R704OTN.pdf), Change Request 6940, May 14, 2010 |
| S4 | [CMS X12N 275 companion guide 2.0](https://www.cms.gov/files/document/x12-275-health-claim-services.pdf), February 29, 2024 |
| S5 | [Claims Processing Manual, chapter 15](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c15.pdf), section 30.1.2 |
| S6 | [Claims Processing Manual, chapter 20](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c20.pdf), sections 10, 160.1 and 210 |
| S7 | [CMS Pub. 100-04, Transmittal 2041](https://www.cms.gov/Regulations-and-Guidance/Guidance/Transmittals/downloads/r2041cp.pdf), Change Request 6947, August 31, 2010, chapter 1 sections 10.1.1 and 10.1.1.1 |
| S8 | [Claims Processing Manual, chapter 1](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c01.pdf), revision 13725 (April 10, 2026), sections 10.1.1, 10.1.1.1, 50.2.3 (a series of bills for one course of treatment, given there for partial hospitalization), 60.1.3 (a bill with no covered services, code `0`), 70.1 and 80.3.2 (its “Consistency Edits for Institutional Claims” lists the claim frequency codes) |
| S9 | [CMS 837I companion guide 10.0](https://www.cgsmedicare.com/pdf/edi/837I_compguide.pdf), August 2026, from CGS |
| S10 | [CMS 835 companion guide 8.0](https://www.cgsmedicare.com/pdf/edi/835_compguide.pdf), August 2026, from CGS |
| S11 | [CMS Pub. 100-20, Transmittal 11535](https://www.cms.gov/files/document/r11535otn.pdf), Change Request 12784, August 5, 2022: the Combined Common Edits and Enhancements Module edits the Medicare contractors apply to 837P claims |
| S12 | [Claims Processing Manual, chapter 26](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c26.pdf), items 24A, 24B and 32 of the CMS-1500 form; revision 14466 (May 27, 2026), sections 10.8.2 and 10.8.3: the Medicare specialty codes of physicians and of other practitioners |
| S13 | [CMS-1500 crosswalk to 837P loops and segments](https://med.noridianmedicare.com/web/jeb/topics/claim-submission/cms-1500-crosswalk-emc-loops-segments), from Medicare contractor Noridian, updated April 23, 2024 |
| S14 | [Claims Processing Manual, chapter 25](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c25.pdf), revision 12423 (December 20, 2023), form locators 4, 42, 44, 45 and 46 of the CMS-1450 form |
| S15 | [CMS-1450 paper claim to electronic claim crosswalk (5010)](https://medicare.fcso.com/edi/edi-cms-1450-paper-claim-electronic-claim-crosswalk-5010), from Medicare contractor First Coast, January 14, 2026 |
| S16 | [837I version 5010A2 to CMS-1450 crosswalk](https://www.cgsmedicare.com/pdf/asc_837i_5010a2_2014.pdf), from Medicare contractor CGS, revised December 14, 2016 |
| S17 | [Claims Processing Manual, chapter 4](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c04.pdf), revision 13799 (May 28, 2026), sections 10.7.1 and 61.1: uncoded revenue code lines, whose cost, with revenue code status indicator N, counts toward outlier payments |
| S18 | [CMS 835 health care claim payment/advice companion guide 3.0](https://www.cms.gov/Medicare/Billing/ElectronicBillingEDITrans/Downloads/5010A1835CG-Revised.pdf), July 25, 2012: the implementation, and the qualifier and code values that apply to Medicare |
| S19 | [CMS 835 flat file, version 5010A1](https://www.cms.gov/medicare/billing/electronicbillingeditrans/downloads/835-flatfile.pdf), updated January 10, 2023: each element's name, size and type |
| S20 | [Claims Processing Manual, chapter 22](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c22.pdf), revision 11427, sections 30 (balancing), 60.1 (group codes) and 60.3 (remark codes) |
| S21 | [Claims Processing Manual, chapter 22, 2004 revision](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c22_remit_phase3_apr24-03_r2.pdf), sections 40.5.1 and 40.5.2 (the intermediary and carrier companion documents) and section 50.4 (the standard paper remittance crosswalk to the 835), for the 4010A1 835 whose elements S24 carries into 5010 |
| S22 | [CMS Pub. 100-20, Transmittal 1318](https://www.cms.gov/files/document/r1318otnpdf), Change Request 8297: the allowed amount in `AMT` `B6` for a line, and the deductible and coinsurance as group PR with reasons 1 and 2 |
| S23 | [CMS Pub. 100-04, Transmittal 2739](https://www.cms.gov/regulations-and-guidance/guidance/transmittals/downloads/r2739cp.pdf), Change Request 8378, July 25, 2013: reason 253 for sequestration |
| S24 | [835 version 4010A1 to 5010 crosswalk](https://www.cms.gov/Medicare/Billing/ElectronicBillingEDITrans/downloads/remittance4010a1to5010.pdf), from CMS |
| S25 | Medicare Provider and Supplier Taxonomy Crosswalk, from CMS, listed in the [data.cms.gov catalog](https://data.cms.gov/data.json): each Medicare specialty code with the provider taxonomy codes that go with it, releases of October 2021 to August 2026 checked ([decision 0043](adr/0043-catalog-discovery.md)) |
| S26 | [Claims Processing Manual, chapter 12](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c12.pdf), section 20.4.2, revision 12823 (effective October 8, 2024): the places of service paid at the facility and at the non-facility rate |
| S27 | [Medicare Secondary Payer Manual, chapter 5](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/msp105c05.pdf), revision 13783, section 40.7.3 (its first part): Medicare's 835 after another insurer paid first, with what that takes off Medicare's payment as group OA, reason 23 |
| S28 | [Remittance Advice Resources and FAQs](https://www.cms.gov/Outreach-and-Education/Medicare-Learning-Network-MLN/MLNProducts/Downloads/ICN905367TextOnly.pdf), CMS booklet ICN 905367, November 2019, the Adjusted Service lines Report: claim status 22 is the reversal of a previous payment, whose negative amounts negate the original claim; another claim gives the corrected amounts |

### Field rules

| Segment or element | How Breaking B uses it | Source |
| --- | --- | --- |
| `ISA` | The interchange header. Its 16 elements have fixed sizes, so every position is filled. The character after `ISA` separates elements; the last element is the component separator; the character after it ends every segment. The delimiters are the submitter's choice, never assumed | S1 section 6.1 and Table 3; S3; S4 |
| `ISA11` | The repetition separator | S1 Table 3 |
| `ISA13`, `IEA02` | The interchange control number, the same in both | S3 |
| `IEA01` | The number of functional groups | S3 |
| `GS`, `GE` | One functional group per interchange | S1 section 7.2 |
| `GS06`, `GE02` | The group control number, the same in both | S3 |
| `GS08` | `005010X222A1` for an 837P file | S1 Table 4 |
| `GS08` `005010X223A2` | An 837I file, read with the 837I rules below | S9 Table 3 |
| `GS08` `005010X221A1` | An 835 remittance file: refused as a job with a message, and read with the [835 rules](#835-field-rules) when attached to one | S10; S18 |
| `GE01` | The number of transactions | S3 |
| `ST01` | Must be `837` | S1; S2 Figure 3 |
| `ST02`, `SE02` | The transaction control number: 4 to 9 characters, unique in the interchange, the same in both | S1 Table 7; S3 |
| `ST03` | The same implementation as `GS08` | S2 Figure 3 |
| `SE01` | The number of segments from `ST` to `SE`, both included | S2 Figure 3; S3 |
| `HL` | Starts a level: the billing provider or the subscriber. Ends the claim before it. A patient level (`HL03` `23`), which Medicare never receives, keeps its subscriber's payer, and its claims are skipped ([who pays](#837p-files)) | S2 Figure 3; S1 Table 6 |
| `NM101` `85` | The billing provider; its `N4` follows | S2 Figure 3; S1 Table 12 |
| `NM101` `IL` | The subscriber, who for Medicare is always the patient: no patient level is sent | S1 Table 6; S2 Figure 3 |
| `NM108` `MI`, `NM109` after `NM1*IL` | The Medicare Beneficiary Identifier: 11 positions in the format S1 gives. Held in memory to link claims, never kept; any other value links nothing | S1 Table 16; S13 item 1A |
| `DMG01` `D8`, `DMG02` after `NM1*IL` | The subscriber's birth date, as `CCYYMMDD`. Held in memory to link claims, never kept | S1 Table 17; S2 Figure 3; S13 item 11A |
| `NM108` `XX`, `NM109` after `NM1*85` | The billing provider's National Provider Identifier (NPI), ten digits. Held in memory to link claims, never kept | S2 Figure 3; S13 item 33A |
| `N402`, `N403` after `NM1*IL` | The patient's state and ZIP code, which price equipment | S2 section 6; S6 |
| `N403` after `NM1*85` | The billing provider's ZIP code, where the service was performed when the claim names no service facility; `9998` in the last four digits means they are not known | S1 Table 12; S7 |
| `NM101` `77` and its `N403` | The service facility's ZIP code, nine digits where CMS requires them: before the claim's first `LX` for the claim (loop 2310C), after it for that line (2420C), which takes precedence | S11 edits 2310C and 2420C; S8 section 10.1.1.1; S12 item 32; S13 |
| `NM101` `PW` and its `N403` | The ambulance pickup point's ZIP code: for the claim (2310E) or for a line (2420G), which takes precedence | S11 edits 2310E and 2420G; S5 |
| `SBR01`, `SBR09` | At the subscriber's level (2000B), before `CLM`: the payer's turn (`P` when Medicare pays first, `S` or `T` when it pays later) and the claim filing indicator (`MB` for Part B; `MA`, Part A, is taken too, for hospitals' claims). Only whether Medicare pays later is kept. The same segment inside a claim is another insurer's and is skipped | S1 Table 14 |
| `NM1` and `N4` with other entity codes after `CLM` | Skipped, such as the drop-off point (`45`) | S11 |
| `CLM01` | The claim control number, at most 38 characters, to match results and remittances to claims. Medicare stores and returns its first 20 | S1 Table 19 |
| `CLM05-1` | The claim's place of service, used for a line that gives none | S11 edit 2300.CLM05-1; S12 item 24B; S13 |
| `CLM05-3` | The claim frequency code. Only `1`, an original claim, is priced, as Medicare requires; a replacement (`7`), a void (`8`) or any other value skips the claim with a message saying why, so a corrected claim is never counted twice | S2 Table 18 |
| `LX` | Starts a service line | S2 Figure 3 |
| `SV101-1` | Must be `HC`: the code is a HCPCS code | S1 Table 35; S2 Figure 3 |
| `SV101-2` | The code | S1 Table 35; S2 Figure 3 |
| `SV101-3` to `SV101-6` | Up to four modifiers, in their positions | S1 Table 35; S2 Figure 3 |
| `SV102` | The line charge, at most 99,999.99, with at most two decimal places. S1 requires more than 0; a zero charge is read anyway, so its charge review flags it | S1 Table 35 and section 7.2 |
| `SV103` | `MJ` anesthesia minutes, which a line with an anesthesia modifier must count, or `UN` units, which any other must | S1 Table 35 |
| `SV104` | The units or minutes, at most 9,999.9. Ambulance mileage (A0425, A0435, A0436) without units is read as 0.1, as contractors default it | S1 Table 35; S5 section 30.1.2 |
| `SV105` | The line's place of service, which takes precedence over the claim's | S1, the note before Table 21; S11 edit 2400.SV105; S12 item 24B; S13 |
| `DTP01` `472`, `DTP02` `D8`, `DTP03` | The line's date of service, as `CCYYMMDD` | S1 Table 40; S2 Figure 3; S11 |
| `DTP02` `RD8`, `DTP03` | A range, as `CCYYMMDD-CCYYMMDD`, whose first date is not after the second. Priced on the first date, which Medicare takes as the line's date of service, with `SV104` counting the services in it. Its number of days decides the [unit limits](payment-systems/coding-edits.md#how-breaking-b-applies-them) | S11 edits 2400.DTP03; S8 section 70.1; S6 section 210; S12 item 24A |
| `PRV01` `PE`, `PRV02` `PXC`, `PRV03` | After `NM1*82`, the rendering provider's taxonomy, at most 50 characters, for the claim (2310B, before the first `LX`) or a line (2420A), whose own takes precedence. Any other qualifier is skipped | S11 edits 2310B.PRV and 2420A.PRV; S13 item 24J |

In an 837I file, the envelope, `HL`, `NM1*IL`, `DMG` and `N4` rules above apply as written, with these differences and additions:

| Segment or element | How Breaking B uses it | Source |
| --- | --- | --- |
| `NM108` `XX`, `NM109` after `NM1*85` | The billing provider's NPI: matched to the hospital's CCN in CMS's outpatient Provider Specific File, and held in memory to link claims; never kept | S15 form locator 56; S16 form locator 56 |
| `N403` after `NM1*85` | The billing provider's ZIP code; `9998` in the last four digits means they are not known | S9 Table 9 |
| `NM101` `77` and its `N403`, before the first `LX` | The service facility's ZIP code (2310E), where the service was performed. An 837I has no line-level service facility | S9 Table 18 |
| `NM109` after `NM1*IL`, `DMG02` | The Medicare Beneficiary Identifier, in the same format as for 837P, and the birth date: held in memory to link claims, never kept | S9 Table 11; S15 form locator 10 |
| `CLM01` | The claim control number, as for 837P | S9 Table 13; S16 form locator 3a |
| `CLM05-1` | The type of bill's facility type and classification: `13`, a hospital outpatient bill, and `85`, a critical access hospital's, are priced; any other is skipped. Its frequency is in `CLM05-3` | S14 form locator 4; S15 form locator 4; S16 form locator 4 |
| `CLM05-3` | The frequency, the last digit of the type of bill. An original bill is priced: `1` for one bill, or `2`, `3` or `4` for the first, a continuing or the last of a series of bills for one stay or course of treatment. A replacement (`7`), a void (`8`), a bill with no covered services (`0`) or any other value skips the claim with a message saying why | S8 sections 50.2.3, 60.1.3 and 80.3.2 |
| `LX` | Starts a service line | S9 Table 23 |
| `SV201` | The revenue code, four digits: checked, not kept. On type of bill 85x, 096x, 097x and 098x mark the clinicians' services | S14 form locator 42; S16 form locator 42 |
| `SV202` empty | An uncoded line: left out, since only outlier payments use its cost | S17 |
| `SV202-1` | `HC` for a HCPCS code; `HP` for a HIPPS rate code, which is flagged as not priced | S9 Table 23; S16 form locator 44 |
| `SV202-2` | The code | S9 Table 23; S16 form locator 44 |
| `SV202-3` to `SV202-6` | Up to four modifiers, in their positions | S9 Table 23; S14 form locator 44 |
| `SV203` | The line charge, with at most two decimal places. S9 requires more than 0; a zero charge is read anyway, so its charge review flags it | S9 Table 23; S16 form locator 47 |
| `SV204` | `UN` units, or `DA` days, which are flagged as not priced | S15 form locator 46 |
| `SV205` | The units: more than 0, at most 999,999.9, with at most one decimal place | S9 Table 23; S14 form locator 46; S16 form locator 46 |
| `DTP01` `472`, `DTP02` `D8`, `DTP03` | The line's date of service, as `CCYYMMDD`. An outpatient bill gives one date for each line, so a range skips the claim | S14 form locator 45; S15 form locator 45; S16 form locator 45; S9 Table 23 |
| `SV1` in an 837I claim, `SV2` in an 837P claim | Skips the claim | S9; S1 |

### 835 field rules

The envelope (`ISA` to `IEA`, `GS`, `GE`, `ST`, `SE`) is checked as for an 837 file, with `ST01` `835` and `GS08` `005010X221A1` (S18), except that an interchange may hold more than one functional group: S1 limits an 837 file to one, and no CMS 835 source sets such a limit. Every other segment is skipped. An adjustment amount reduces the payment, and a negative one increases it (S20 section 30).

| Segment or element | How Breaking B uses it | Source |
| --- | --- | --- |
| `BPR02` | The transaction's total payment to the provider, shown as reported in the report's summary. Required | S19 |
| `BPR16` | The day the check was issued or the transfer took effect, `CCYYMMDD`, kept with each claim. It orders a payment, the reversal that took it back and the one that replaced it | S19 |
| `CLP` | Starts a remittance claim, which ends at the next `CLP`, `LX`, `PLB` or `SE` | S19 |
| `CLP01` | The patient control number the 837 claim gave in `CLM01`, or its first 20 characters. At most 38 characters. It matches the remittance claim to the job's claim, and is treated as protected health information (PHI) | S19; S21 section 50.4 |
| `CLP02` | The claim status code: `1`, `2`, `3`, `4`, `19`, `20`, `21`, `22` or `23`. Shown as reported; only `22`, a payment taken back, is interpreted | S19; S28 |
| `CLP06` | The claim filing indicator: `MA` or `MB` when Medicare paid the claim. Any other value keeps its lines from being compared | S19 |
| `CLP03`, `CLP04`, `CLP05` | The claim's charge, payment to the provider and patient responsibility, as reported, in the REST API rows and the JSON downloads. Lines are compared, not claims | S19; S20 section 30 |
| `CAS01` | The group code, two characters; `CO`, `OA` and `PR` apply to Medicare | S18; S20 section 60.1 |
| `CAS02` to `CAS19` | Up to six adjustments, each a reason code, an amount and an optional quantity. Before the claim's first `SVC` they are the claim's, after it the line's | S19; S21 section 40.5.2 |
| `CAS` group `PR`, reasons `1` and `2` | The deductible and the coinsurance, which recalculate the estimated Medicare payment | S22 requirements 8297.2 |
| `CAS` reason `253` | Sequestration | S23 requirement 8378.1 |
| `CAS` group `OA`, reason `23` | What another insurer's payment took off Medicare's. In S27's first example the other insurer paid $720 of a $1,000 charge and Medicare $80, and this is the other $920 | S21 section 40.5.1; S27 |
| `MOA03` to `MOA07` | The claim's remark codes, shown as reported | S19; S20 section 60.3 |
| `SVC01-1` | The code qualifier: `HC` (HCPCS), `HP` (HIPPS), `N4` (national drug code) or `NU` (revenue code), those that apply to Medicare. Only `HC` and `HP` lines can match a priced line | S18 |
| `SVC01-2` to `SVC01-6` | The code paid and up to four modifiers, in their positions | S19; S21 section 50.4 |
| `SVC02` | The line charge, which the priced line's charge must equal to match it | S19; S21 section 50.4 |
| `SVC03` | The line's payment to the provider, compared with the estimated Medicare payment | S19; S21 section 50.4 |
| `SVC05` | The units paid. With no `SVC07`, they are the units billed, so other units than the priced line's mean the line needs review | S19; S21 sections 40.5.2 and 50.4 |
| `SVC06` | The code and modifiers submitted, which Medicare reports when it changed them: they match the priced line, and the line needs review | S19; S21 sections 40.5.2 and 50.4 |
| `SVC07` | The units submitted, which Medicare reports when it paid a different number: the line needs review, and other units than the priced line's are said too | S19; S21 section 40.5.2 |
| `DTM01` `472`, `150`, `151`; `DTM02` | The line's date of service, or the first and last days of its service period, as `CCYYMMDD`. A priced line matches when its date falls within | S19; S21 section 50.4 |
| `AMT01` `B6`, `AMT02` | The line's allowed amount, compared with the estimated allowed amount. Other amounts are not used | S18; S22 requirement 8297.1 |
| `LQ01` `HE`, `LQ02` | A line's remark code, shown as reported | S18; S20 section 60.3 |
| `PLB02` | The fiscal period date of the provider-level adjustments | S19 |
| `PLB03-1`, `PLB04` to `PLB14` | Up to six provider-level adjustments, each a two-character reason code and an amount, shown apart from the claims and never allocated to them. `PLB01`, the provider, and `PLB03-2`, which may hold a claim's or beneficiary's number, are never kept | S19; S21 section 40.5.2, Table 3 |

## Facility and non-facility rates

An 837P line's place of service decides which physician fee schedule rate applies, for dates of service from October 8, 2024: S26 lists the places paid at the facility rate (such as `19`, `21`, `22`, `23` and `24`) and those paid at the non-facility rate (such as `11` and `12`). Outpatient therapy, marked by its plan of care modifier GN, GO or GP, takes the non-facility rate wherever it is furnished (S26); at an inpatient place (`21`, `51` or `61`) the modifier and the place disagree, so the line sets no setting. A place S26 lists for neither, or an earlier date, sets no setting, so the line keeps both estimates. The setting is upload-marked like the other values read from the file. Place of service `24` sets the facility rate for the practitioner; the ASC's own payment is still not priced in bulk ([open item 66](open-items.md)).

## Which ZIP code prices a line

Medicare prices most services by where they were performed, equipment by the patient's permanent residence and ambulance by the pickup point ([ADR 0027](adr/0027-claim-locations.md)). An 837P claim keeps each of these ZIP codes, and each line takes the one its payment system needs. An 837I claim keeps the same ones but the pickup point, and names its service facility for the claim only (2310E, S9 Table 18):

- **Where the service was performed.** The line's own service facility (2420C), else the claim's (2310C), else the billing provider's address, since the service facility address is sent only where the service was performed elsewhere (S7, S8). For the 5010 claim, CMS prices by the service location on the claim whatever the place of service, so a service in the patient's home (`12`) takes the home address the claim gives (S8 section 10.1.1). A home service whose claim gives no service facility address is never priced at the billing provider's office, and no physician amount is for a whole state: it is flagged, and review asks for the ZIP code of the home.
- **Equipment.** Where the patient lives: the subscriber's ZIP code and state (S2, S6), whatever the place of service. With the ZIP code, the rural amount and former bidding areas apply. Without it, the state prices the line only where the item has neither there; otherwise the line is flagged.
- **Ambulance.** The line's own pickup point (2420G), else the claim's (2310E) (S11). Without one the line is flagged.
- **Other lines**, such as drugs, are not priced by location, so no ZIP code is used for them.
- **Lines whose payment system is not known yet**: lines whose code or modifier waits for review, Level I lines while CPT content is off, and lines that could not be checked. They keep only the patient's state until review fixes them.

A line priced on a state alone carries the label that the exact location was not confirmed. Nine-digit ZIP codes are kept, except a `9998` extension, which means unknown; ZIP codes are looked up in CMS's ZIP code files for the date of service. The ZIP codes are kept with the job's other inputs for as long ([ADR 0009](adr/0009-upload-privacy.md)), so a line corrected in review is located again (see [Review](#review)).

In a CSV, the ZIP code column is the one that prices the line. An 837I line's hospital outpatient payment is priced by the hospital's CCN, never the area a ZIP code lies in ([ADR 0041](adr/0041-zip-code-areas.md)), so a line that the CCN could price stays flagged without a confirmed one; its other estimates that need a location take the service facility's ZIP code, else the billing provider's.

Bulk jobs do not price the ambulatory surgical center (ASC) payment system: a CSV file has no setting column, and an 837P place of service is not mapped to the ASC setting ([open item 66](open-items.md)). An 837P line with place of service `24` takes the physician fee schedule's facility rate ([facility and non-facility rates](#facility-and-non-facility-rates)), never the ASC payment.

## Claims linked in a file

Some rules span claims: a date of service medically unlikely edit (MUE) sums a code's units for the same provider or supplier, beneficiary and date, and denies the units on the current claim above the limit ([coding edits](payment-systems/coding-edits.md#effects-cms-documents)). In an 837 file, while it is read, Breaking B matches each claim's patient, by Medicare Beneficiary Identifier and birth date, and its billing provider, by NPI. Only numbers that count from 1 within the job are kept, never the identifiers ([ADR 0009](adr/0009-upload-privacy.md#linking-claims)).

- **Linked.** A claim's date of service MUEs count the lines of earlier claims in the file with the same patient and billing provider numbers, as they stand after review, with all their units, including units an edit denied there, since CMS says the units reported are summed (open item 62). A line marked as an assistant at surgery's (AS or a confirmed assistant modifier) is another provider's, and is not counted with a line that is not. Claims are taken in file order, since the order the contractor would process them in is not known. The check names the claims and lines it counted. Each claim keeps its own results.
- **Denied across claims.** For a supplier's claims, the billing provider is the supplier, so units above the limit are denied on the later claim. For a practitioner's claims, the rendering provider is not read and one billing provider can bill for several clinicians: the finding is undetermined and the amounts are before edits.
- **Not linked.** A claim with no identifier in the Medicare format, or no billing NPI, and every claim whose identifier the file gives with different birth dates, is linked to nothing; its date of service MUEs report `claims_not_linked`.
- **Outside the file.** Claims Breaking B cannot see still count, so a check within the limit stays `partially_checked` with `requires_claim_history`.
- **Diagnostic tests.** A diagnostic cardiovascular or ophthalmology technical component ranks with the same indicator's lines of earlier linked claims on its date, not an assistant's, as CMS ranks across claims. Where the line's own is the highest, it is estimated in full and the check says CMS would reduce the earlier claim's instead. Imaging on an earlier linked claim that day is named in a partly checked finding and not ranked, since the file does not give the session ([physician fee schedule](payment-systems/physician-fee-schedule.md#multiple-and-bilateral-procedures)).
- **Insulin for a pump.** The $35 monthly coinsurance limit is the patient's across claims. A linked claim carries no amounts, so an insulin line whose earlier linked claim had insulin for a pump in a month the line is for (three months for JL, on either line) reports `insulin_limit_shared`, naming that claim, and keeps its amounts ([Part B drugs](payment-systems/part-b-drugs.md#insulin-for-a-pump)).

A CSV file has no patient or provider fields, so its claims are not linked.

## Review

![The Review section of a bulk job: Price all, and claim 1 flagged because its cane line needs a ZIP code, with Edit claim.](screenshots/job-review.png)

Flagged claims are listed first, each line with its reason: a value it needs, or a code, modifier or unit count that the pricing engine refuses as entered, such as JW with JZ, or modifiers Medicare lists no amount for where it lists the code with others. **Edit claim** opens the claim's lines for editing, on the job page rather than in a worksheet ([ADR 0028](adr/0028-job-review.md)). It offers the rental month where a line is rented, and asks for the number of patients on a shared ambulance trip where a line needs it, since no file carries them. The rental month is chosen from the months that Medicare pays alike, as on the worksheet, and not asked where KH, KI or KJ gives it. A line given another code is saved without its month, and asked again if that code is rented. **Save edits** checks the lines again and keeps a line's original values beside the new ones while they differ; the place of service stays as read, and an 837P line's facility or non-facility rate is chosen again from it and the edited date and modifiers, as reading the line did. An 837I job's review lists every claim, flagged or not, each line with the CCN found for the billing provider's NPI; **Price all** confirms them, and **Edit claim** shows a **Hospital CCN** column to change one. The line keeps its setting. An 837 line is located again for its payment system and date from the ZIP codes its claim kept, so correcting a code from equipment to ambulance, or the reverse, needs no ZIP code; a ZIP code or state other than the one read is kept, also when the same edit is sent again, and a value outside the worksheet's rules is refused field by field. A line whose date of service has no rates is located by the latest earlier ones. With **Use earlier rates** it is also flagged for what they need or refuse, as on a date they cover; without it, no answer would give an estimate, so nothing is asked. Whether a line still needs a value is the pricing engine's decision: a month modifier gives the rental month, and a state alone prices equipment only where the state has no rural amount and no former bidding area. With a correction typed and not saved, **Price all**, **Edit claim** on another claim and leaving the page ask first. **Price all** prices every claim. Lines still flagged are listed with their reason in the results, and nothing that depends on them is estimated.

![An 837I outpatient file's synthetic claim in review, being edited, with the Hospital CCN column prefilled from the billing provider's NPI.](screenshots/job-review-837i.png)

Skipped claims are listed with their position and reason, a page at a time, in review and once the job is complete. Claims for other insurers are only counted there; **Skipped claims (CSV)** downloads them all. When every claim is skipped, the file is refused, and the message names the first five positions and reasons, since a refused job keeps nothing.

## Results and downloads

![A complete bulk job's summary: status bars for priced lines, lines with no estimate, and flagged and skipped claims, what to do about the flagged ones, the two lines with no estimate counted once, allowed totals per payment system with the lines each includes, marked partial because those two lines are left out, and counts by reason and by charge review.](screenshots/job-summary.png)

- **Summary.** Every line counted once, by what came of it: priced, priced with earlier rates, denied by a coding edit, no allowed amount, paid at cost (a critical access hospital's own service), or no estimate. Then the claims flagged, which can be fixed from here, those skipped, which must be corrected in the file, and those for other insurers, which need nothing; each count is labeled as lines or claims. A bar filters the table to its lines. Allowed totals per payment system and date basis follow, with estimates as of a reference date totaled apart for each reference date. Where a payment system has both national amounts (lines without a place) and local ones, they are totaled apart too, each marked, since they are never added together; an amount that is the same everywhere then stands on its own. Each says how many of its lines it includes. Lines with no estimate have no payment system, so they are counted once, above the totals, and no total is complete while there are any. A total is complete only when no line it could include lacks an allowed amount; one that includes none shows no amount, never $0.00; otherwise it is a subtotal, marked **Partial** with the number of its own lines that have no amount, or that some lines have no estimate ([pricing explanations](pricing-explanations.md#reading-the-result)), and filtering by reason finds the lines it leaves out. Totals add allowed amounts only: the Medicare and patient shares depend on each patient's deductible, which cannot be drawn down across claims because nothing identifying the patient is kept ([ADR 0009](adr/0009-upload-privacy.md)). Counts by reason, in the catalog's general words ([reason codes](reference/reason-codes.md)), and by charge review follow; the downloads and the API have the codes.
- **Lines.** One row per service line, flagged claims first, with the CSV download's column names, 10 to a page, with filters by status, flag and reason. The table leads with what each line came to, with the code's description under it: claim, line, code, modifiers, date of service, status, the allowed amount, Medicare's payment and the patient's share when the deductible is met, and the reason a line has no amount; **Show every column** adds the inputs, the payment system, the amounts when the deductible is not met, the charge review, CMS's coverage indicator and **Attention**: what could change the line's amounts or leave them incomplete, such as a coding edit that was not checked, leaving out what the reason says already. The status says when a line was priced with earlier rates and as of which date, and when an input was edited before pricing. A line without any amount is **Estimate unavailable**, alone on its claim or beside lines that have one, and takes the earlier rates you asked for where they have an amount. A line with some amount but no allowed amount, such as one Medicare pays within another service, says **No allowed amount** as its status, never **Priced**, and its reason says why; the CSV and JSON give it the status `priced`, with an empty allowed amount. A line Medicare's [coding edits](payment-systems/coding-edits.md) deny says **Denied**, with the edit as its reason, before what its claim was flagged for; the CSV and JSON give it the status `priced`, with $0.00 allowed and that reason. The CSV summary counts both among the priced; the screen, and `outcomes` in the API's summary, count each apart. On a phone each line is a card, each value under its column name. A hospital outpatient line whose OPPS estimate is withheld is priced if it keeps a physician fee schedule facility estimate; its OPPS estimate then shows each amount as unavailable, with the reason, and none of the labels or math the amounts would have had; the row gives that reason, so the counts by reason code include it. A line still flagged for its CCN when the job is priced is withheld this way, with the flag as the reason. **Open**, in the **Worksheet** column on a claim's first line, copies the claim into the worksheet as a separate estimate, kept in that page's memory and marked as imported ([pricing explanations](pricing-explanations.md#the-worksheet)). The worksheet has one provider type and one setting, so when the job priced the claim's lines as different provider types or at different rates, it first says which line was priced how and that the worksheet's estimate can differ. A line kept out of pricing, such as one counted in days, or in minutes for a code not paid by them, stays out of the worksheet, and the page says so first (EDI-07).
- **Downloads**, available once the job is complete, which never change or delete it: lines as CSV, a summary CSV, the full result as JSON, with each line's steps on request, and lines as newline-delimited JSON (NDJSON). A CSV cell that a spreadsheet would run as a formula starts with `'`. **Cost sharing** says when neither the deductible nor coinsurance applies to a line, which is why its patient amounts are $0.00. Descriptions are looked up as a file is made, on each line's date of service, and are never kept with the job; a CPT code has one only while **Bulk results and exports** shows CPT content. The charge review comes with its reason, such as _Not compared: no charge supplied_. A line priced on its date keeps that estimate in the CSV and the table, with **Priced as of** empty in the CSV and no date in the table's status, even when the estimate with earlier rates you asked for adds what its date lacks, such as the Medicare and patient shares; the JSON downloads hold both. Where a physician fee schedule line has an estimate per setting (a CSV line, or an 837P place of service that sets neither rate) or per qualifying Alternative Payment Model (APM) participant status, the CSV, the table and the job totals show the non-facility, not-qualifying estimate, named in the CSV's **Setting** and **Qualifying Alternative Payment Model participant** columns and in the table's **Payment system** column; the JSON downloads hold every estimate.
- **On paper.** The browser's own print, or its PDF, has the summary and the page of lines on the screen, with which ones they are under them, such as "1 to 10 of 137 lines"; the downloads have them all. A payment check adds what matches and what differs, the page of rows on the screen, the 835 files and their provider-level adjustments.

## Payment reconciliation

Payment reconciliation compares what Medicare reported paying in an 835 remittance advice with the job's estimates, line by line, for a person to review ([ADR 0042](adr/0042-payment-reconciliation.md)). It never concludes that a payment was wrong.

**Checking a payment.** When a payment arrives, open **Bulk jobs** and use **Check what Medicare paid**: add every claim file that has claims in the payment (837) and the payment file (835), then **Compare payments**. From 2026, Medicare pays clinicians who are qualifying Alternative Payment Model (APM) participants a higher rate, which neither file says, so the check asks once for all the claims; the answer prices the job and every comparison, the job's page shows it, and a claim opened in the worksheet takes it along. [CMS's lookup](https://qpp.cms.gov/participation-lookup) gives the status by National Provider Identifier (NPI); performance year 2024 decides 2026, and 2025 decides 2027 ([physician fee schedule final rule for 2027](https://www.federalregister.gov/documents/2026/11/09/2026-22743/medicare-and-medicaid-programs-cy-2027-payment-policies-under-the-physician-fee-schedule-and-other)). Left as **Not known**, for some clinicians only or when you are not sure, both rates are compared, and a line whose result depends on them needs review. The answer can be given or changed later, on the job's page once a payment is attached, where any line's amount depends on it (choose another, then **Price again with this answer**; while the job waits in review, **Save this answer** keeps it for the pricing to come), or with `qpStatus` in `PATCH /api/v1/jobs/{id}`: the job is priced again with the same Medicare files and the payment is compared again. The claim files become one job, titled **Payment check**, so an 835 that covers several files gives one report. With no claim flagged it is priced and compared at once; otherwise, and always for 837I claims, whose CCNs need confirming, it waits for **Price all and compare**. A file that cannot be read is named and the others stay, so only that one needs replacing.

**Attaching.** On an 837P or 837I job's page, **Attach 835**, or dropping files on its box, adds one or more remittance files while the job is ready for review, waiting, pricing or complete. A payment often arrives after the job is deleted; it is then checked as above, with the claim files again. Over the REST API, `POST /api/v1/jobs/{id}/remittances` takes the file as the request body, with the same media types and limits as an upload. A job takes up to 10 files; attaching the same bytes again keeps one copy. The reconciliation runs once the job is complete, and again after each file; if pricing fails, a reconciliation waiting for it fails too, with the reason, and so does comparing again. A CSV job has no claim control numbers to match, so it takes no 835.

**Matching.** A remittance claim answers the job's claim whose control number its patient control number repeats (S21 section 50.4), when one job claim and one remittance claim have that number. Where more have it, their lines tell them apart:

- **Each remittance claim answers the one claim that has all its lines**, as when a practice sends the patient's account number with every visit. One that fits none of them is _Unmatched_; one that fits several, such as a claim sent twice, leaves them uncertain.
- **Several remittance claims answer one claim together** when each has other lines of it.
- **The answer that is not a denial stands** when every other one denied the claim, and each row says so: a claim denied and then paid, or one paid and then denied when it was sent again, since Medicare changes a payment only by taking it back first (S28). An answer that allowed the service and paid nothing, as when all of it went to the deductible, is not a denial. When every answer is a denial, the latest stands. When two of them allowed something and neither was taken back, which stands is not known.

Up to 100 claims and 100 remittance claims with one number are told apart, a design value.

**Numbers Medicare shortens.** Medicare returns only the first 20 characters (S1 Table 19, S9 Table 13), so those also answer a longer number, when no other claim of the job has them.

**Lines.** A remittance line answers the priced line with the code and modifiers the claim gave (`SVC06` when Medicare changed them, else `SVC01`), the same charge, and a date of service within the line's dates when the remittance gives them, only when neither could answer another; modifiers in another order still answer. A hospital's remittance also lists revenue codes without a HCPCS code, which Breaking B does not price: one paid nothing is left out, and one paid something is _Unmatched_ and says so. A claim or line that could match more than one is listed as _Needs review_ with no comparison ([open item 84](open-items.md#decisions)); if you sent a claim again, add the files again without the one Medicare did not answer. The row says so, says where the other claim is when it was skipped, and says when claims only share their first 20 characters. In a job of several claim files, a line that was not matched names its file, in the order added, and its claim there, on screen and in the CSV download; lines that answer nothing are listed on both sides as _Unmatched_. A skipped 837 claim counts as one of the job's claims ([decision 0009](adr/0009-upload-privacy.md)): a number it shares, whole or as its first 20 characters, is never matched as certain, and a remittance claim that answers only a skipped claim is listed as _Unmatched_, naming the skipped claim's position and why it was skipped, however many remittance claims answer it. Breaking B does not assume a replacement repeats the control number of the claim it replaces.

**Claims without lines, and claims not read.** A remittance claim with no service lines, nothing paid, and adjustments of its own (group CO or PR, none the deductible or coinsurance) that add up to the charge is a claim Medicare denied as a whole: each of the claim's lines is _Denied_ with its own charge, and says the claim's reasons. A remittance claim that cannot be read is listed with its position and why, and the claim it answers says that Medicare answered it.

**Payments taken back.** When Medicare takes a payment back, the 835 repeats the claim with status `22` and negative amounts, and a separate claim gives any corrected amounts (S28), whose charge can be another. Breaking B orders the claims of one control number by the day each was paid (`BPR16`), whichever files they are in and however those were added:

- One claim paid the same day as the last reversal, or later, replaced it: that claim is compared, and each of its rows says Medicare took back an earlier payment.
- None did: each line is listed once as _Needs review_, saying Medicare took the payment back, with the amounts it took. Where the claim taken back has other lines than yours, both sides are _Unmatched_ and say so too.
- Several could have, or a file gives no date: the match is uncertain, as above.

The reversal, and the payment it took back, have no rows of their own, so nothing is counted twice.

**Another insurer paid first.** Breaking B does not work out what Medicare owes after another insurer ([known limitations](known-limitations.md)). A line or claim with that adjustment (group OA, reason 23) is listed as _Needs review_ and says so; only its allowed amount is compared, unless Medicare reports none or $0 because the other insurer paid it all. Such a line is never _Denied_. Where the adjustment is on the claim alone, a line Medicare denied is _Denied_ and says so too, and each row shows the claim's adjustment.

**Who else pays.** A remittance claim whose filing indicator (`CLP06`) is not Medicare's is listed as _Needs review_ and not compared.

**Comparison.** Like with like: the reported allowed amount (`AMT` `B6`) with the estimated allowed amount, and the reported payment (`SVC03`) with the estimated Medicare payment recalculated with the deductible and coinsurance the remittance reports: the allowed amount less both, then the same payment factors and sequestration as any estimate, so its steps show where each amount came from. Where the two allowed amounts differ, the coinsurance is taken as the same share of the estimated one, so the difference in payment is Medicare's alone: for an estimate of $30.00 where Medicare allowed $25.00 with $5.00 of coinsurance, 20 percent, the estimated coinsurance is $6.00. When the deductible took all that Medicare allowed, and less than the estimate, the payment is not compared. A line whose estimate is a known $0, such as a packaged hospital outpatient service, is compared against $0. An 837I line is compared with what the hospital is paid only, which for a service such as therapy comes from the physician fee schedule. Where a line has an estimate per setting or per qualifying APM participant status, each is compared and shown. Amounts within one cent match, a design value: CMS's Pricer and Breaking B can round a step differently by a cent ([open items 82 and 85](open-items.md#decisions)).

| Status | Meaning |
| --- | --- |
| _Matches estimate_ | Both amounts compared are within one cent of the estimate, for every estimate the line has |
| _Potential underpayment_ | The reported amounts are lower than every estimate |
| _Potential overpayment_ | The reported amounts are higher than every estimate |
| _Denied_ | Medicare allowed nothing and paid nothing, and the line's adjustments add up to its charge. Without a reported allowed amount, every adjustment must also be contractual (group CO) or the patient's (PR), as S20 section 60.1 defines them, and none the deductible or coinsurance, which only an allowed service has. The adjustment codes say why. A line whose estimate is a known $0 matches instead |
| _Needs review_ | A comparison cannot be relied on, and the reason says why: the match is uncertain; Medicare took the payment back; another insurer paid first; an amount is negative; no allowed amount is reported; the line's adjustments do not add up to its charge less its payment; Medicare changed the code, modifiers or units; the remittance reports other units billed than the priced line's; the claim has claim-level adjustments; adjustments other than those Breaking B interprets reduce the payment; the amounts differ in opposite directions; the verdict depends on the setting or qualifying APM participant status; another payer paid the claim; or a physician fee schedule line that differs may be another clinician's: the file's taxonomy gave no provider type, or what Medicare allowed is 85 or 75 percent of the estimate, which it pays nurse practitioners, physician assistants and others ([practitioner type](payment-systems/physician-fee-schedule.md#practitioner-type)) |
| _No comparable estimate_ | The estimate's amounts are unavailable, with the reason the job's results give, or are national amounts not comparable to what a contractor paid |
| _Unmatched_ | A priced line or remittance line that answers nothing, or a remittance claim that could not be read |

When claim-level adjustments or uninterpreted adjustments reduce the payment, the allowed amounts are still compared and the payment is not, with the reason. With no allowed amount reported, nothing shows what reduced the payment, so it is not compared either; when the line's adjustments do not add up to its charge less its payment, neither amount is. CMS reference amounts and price references are never compared.

**Provider-level adjustments** (`PLB`) and each transaction's total payment are shown in the summary, as reported, and never allocated to claims. A positive adjustment lowers the payment and a negative one raises it ([Claims Processing Manual, chapter 22](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c22.pdf), retrieved 2026-12-26).

**File numbers.** The report numbers the 835 files in the order they were kept; a refused file takes no number.

**Publication cutoff.** **Compare with the rates of an earlier day** reruns the comparison with the releases CMS had published by a date ([as published on a date](pricing-explanations.md#as-published-on-a-date)), instead of the data the job was priced with. The report labels it a publication cutoff: an effective date, a publication date and the date a contractor put a release in place can differ, so these are not necessarily the rates the contractor used. A line whose rates have no publication date, and were first seen after the day, is not compared and says so (`observed_after_cutoff`): on a new installation, that is any day before its first load.

**Totals.** The report opens with the share of compared lines that match; how much less, and how much more, Medicare paid than estimated, never netted, since each is worked on its own ([ADR 0069](adr/0069-reconciliation-totals.md)); the denied lines, with what was billed and what the estimates would have allowed; and the lines not compared, by status, with remittance claims that could not be read counted as claims, apart. A line with several estimates counts its difference from the closest one. Provider-level adjustments are in no total.

**Codes to check.** Under the totals, the same amounts for each code with a line paid less or more than estimated, or denied, so a difference that repeats across claims can be raised once. The codes with the most money come first, a denied line counted at what was billed. Selecting a code shows only its lines. The first five show until **Show all codes**, and there is no list when nothing differs or when every line has the same code.

**Report.** Selecting a result or a code shows only its lines. The lines with the most money to check come first, by their difference, or by what was billed for a denied line, then the lines not compared, then those that match. Each line, a card on a tablet or phone, gives the claim, date of service, code and description, the charge, the estimated payment, what Medicare paid and the day it did, the difference, the result and the adjustments and remark codes as reported. Where the result needs it, words under it say what Medicare allowed and what was estimated. **Show the math** opens how the estimated payment was worked out, with the deductible and coinsurance the remittance reports. There is no Ask box: what an uploaded claim holds never goes to an artificial intelligence (AI) model, so it could not answer about the claim ([ADR 0069](adr/0069-reconciliation-totals.md)). Downloads, available once the reconciliation is complete: rows as CSV, with a row for each comparison where a line has several and **Counted in totals** saying which one the totals count, a summary CSV with the totals, by code too, the full report as JSON, with each estimate's steps on request, and rows as NDJSON. The REST API serves the same report ([REST API](api.md#payment-reconciliation)); the Model Context Protocol (MCP) server never does. **Delete reconciliation** removes the 835 files and the report at once and leaves the job; **Delete job** hides everything at once and removes it within minutes.

![A complete 837P job's payment reconciliation: a bar and five boxes with the share of lines that match, the amounts paid less and more than estimated, a denied line and a line not compared; two codes to check, each with its amounts; the lines, most money to check first, each with its estimated payment, what Medicare paid, the difference, the result with its reason in words, and the adjustments as reported; the downloads; and the 835 file and the comparison with an earlier day, folded.](screenshots/job-reconciliation.png)

## Limits

| Limit | Value | Basis |
| --- | --- | --- |
| File size | 100 megabytes (MB) | Design value; larger files are split into several jobs |
| Claims per file | 50,000 | Design value |
| Lines per claim | 50 | The most lines priced together in any request. An 837I claim may have up to 449 (S9 Table 23); a longer one is skipped ([open item 78](open-items.md)) |
| Segments per 837 file | 10,000,000 | Measured: a synthetic file at the size and claim limits holds 5,750,017 segments, 17 characters each on average |
| Characters per segment or CSV row | 4,096 | Design value; the longest segment of that file, its interchange header, has 106. A longer CSV row, counted as it streams, refuses the file however many fields it has |
| Jobs and data loads per identity | 10 an hour | Design value, shared with data loads |
| 835 files per job | 10 | Design value; each counts toward the hourly limit, and has the file size and claims limits of an upload |
| Lines per remittance claim | 449 | No claim it answers has more: an 837I claim has at most 449 (S9 Table 23) |
| Adjustments and remark codes per remittance claim | 10,000 | Design value, its lines' included; a claim with more is skipped |
| Provider-level adjustments per 835 file | 10,000 | Design value |
| Transactions per 835 file | 10,000 | Design value; each transaction's total payment is kept with the file |

The reader keeps one claim in memory at a time and builds no tree of levels, so nesting cannot grow it; to link claims, it also holds one identifier for each distinct patient and billing provider until the file is read. `tests/BreakingB.Api.Tests/UploadLimitTests.cs` streams a synthetic 837P file at the limits, 50,000 claims of 38 drug lines (about 98 MB), and `make budgets` checks it. Measured in the development container on 2026-12-10: the reader's live memory grew by at most 21 kibibytes (KiB) over that file, and the upload was read, checked and stored in 173.5 seconds, with the test process's working set peaking at 423 mebibytes (MiB). A page of results from a job at the limits, 1,900,000 lines, must come back within 300 milliseconds in the same test, whose results are short. With results of real size, in a job of 30,000 lines on 2027-01-01, the summary took 990 milliseconds, a page filtered by reason 9 and one filtered to lines without a price 66; the results CSV took 2.2 seconds to write. A job keeps about 5.7 kB a line with its calculation steps, so one at the limits is estimated at 11 GB until it is deleted: turn on storage growth, or lower the limits, on a small database server ([open item 114](open-items.md#decisions)). A body that declares no length is cut off past 100 MB, and the job is refused. A worker renews its 60-second lease after each batch of 100 claims it prices and publishes, never during a batch; how long a batch takes is not measured yet, and a batch that outlasts the lease is priced again by the next worker, up to three attempts in all. A file this size stays in Reading (`validating`) until the reading finishes, so a reverse proxy in front of the API must pass the request body through as it arrives and allow several minutes for the response ([open items](open-items.md#decisions)).

## Privacy

The file is streamed through memory and never written to disk or Blob Storage. Only the pricing inputs and remittance fields [ADR 0009](adr/0009-upload-privacy.md) lists are kept, in the database (encrypted at rest on Azure; with Docker Compose, only if the computer's disk is encrypted), until **Delete job** or the end of retention (24 hours by default, `bulkJobHours` in [settings](reference/settings.md#retention)). The claim control number is treated as PHI. Nothing from an upload reaches logs, telemetry, artificial intelligence (AI) or web lookup, and _Ask about this price_ offers only general questions for imported values. The one exception is a line's code with its loaded description, when the user chooses **Explain in plain language** for it ([ADR 0009](adr/0009-upload-privacy.md#decision-outcome)). Each identity sees only its own jobs; Admins see job health without claim inputs or results.

## Related

- [REST API](api.md#bulk-jobs)
- [ADR 0009: What is kept from uploads](adr/0009-upload-privacy.md)
- [ADR 0010: In-house EDI reader](adr/0010-edi-parser.md)
- [Data licensing](data-licensing.md)
- [Known limitations](known-limitations.md)
- [Open items](open-items.md)
- [Pricing explanations](pricing-explanations.md)
- [Threat model](security/threat-model.md)
