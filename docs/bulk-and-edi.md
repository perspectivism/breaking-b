# Bulk pricing and EDI

Breaking B prices many claims at once from a comma-separated values (CSV) file, an electronic data interchange (EDI) 837 professional claim file (837P), or an 837 institutional claim file (837I) of hospital outpatient claims. Each file becomes a bulk job: it is read once, reviewed, priced by a worker in the background, and its results are downloaded. Bulk jobs need the User or Admin role, or the Batch client application role for programs.

HCPCS is the Healthcare Common Procedure Coding System. CMS is the Centers for Medicare & Medicaid Services.

## Contents

- [Adding a file](#adding-a-file)
- [CSV files](#csv-files)
- [837P files](#837p-files)
- [837I files](#837i-files)
- [Sources and field rules](#sources-and-field-rules)
- [Which ZIP code prices a line](#which-zip-code-prices-a-line)
- [Claims linked in a file](#claims-linked-in-a-file)
- [Review](#review)
- [Results and downloads](#results-and-downloads)
- [Limits](#limits)
- [Privacy](#privacy)
- [Related](#related)

## Adding a file

In the web app, open **Bulk jobs** in the footer, then drop a file on the page or use **Choose file**. Breaking B tells a CSV file from an 837 file, and an 837P file from an 837I file, by its content. **Include provisional estimates when requested-date pricing is incomplete** adds estimates as of a reference date where data for the date of service is missing (off by default).

A job moves through these states:

| State | Meaning |
| --- | --- |
| Reading (`validating`) | The file is being streamed and checked. Its pricing inputs are stored as they are read, and deleted if the file is refused or the upload stops |
| Refused (`rejected`) | The file could not be read; the message says why. Nothing from it is kept |
| Ready for review (`review`) | Read. Flagged claims can be edited before **Price all** |
| Waiting to price (`queued`), Pricing (`running`) | A worker prices the claims; the page updates every 5 seconds |
| Complete (`complete`) | The summary, the results and the downloads are ready |
| Failed (`failed`) | Pricing failed after its retries; the message says why |
| Gone | Deleted at the end of retention or by **Delete job**. There is no `expired` state: the job and its links answer 404 ([ADR 0009](adr/0009-upload-privacy.md#other-handling)) |

Over the Representational State Transfer (REST) application programming interface (API), `POST /api/v1/jobs` takes the file as the request body; `priceAll=true` skips review, except for an 837I file with CCNs to confirm ([REST API](api.md#bulk-jobs)). The body declares `application/edi-x12`, `application/octet-stream`, `text/csv` or `text/plain`, and is read by its content whichever it declares. Other media types and compressed bodies (any `Content-Encoding`) are refused with status 415; nothing is ever decompressed.

## CSV files

One row per service line, with the column names in the first row. Rows with the same claim are priced together, as one encounter, and numbered in row order; without a claim column, each row is its own claim. A claim's rows must be next to each other. Columns are matched by name, ignoring case, punctuation and extra spaces; every other column is ignored and never kept. Values follow the worksheet's rules (code, modifiers, units, charge, ZIP code and state); a claim with a value outside them is skipped with its row and the rule.

| Input | Column names |
| --- | --- |
| Charge | `billed`, `billed amount`, `charge`, `charges`, `submitted charge` |
| Claim | `claim`, `claim control number`, `claim id`, `claim number` |
| Code (required) | `code`, `hcpcs`, `hcpcs code`, `procedure code` |
| Date of service (required) | `date`, `date of service`, `dateofservice`, `dos`, `service date` |
| Modifiers | `mod`, `mod 1` to `mod 4`, `mod1` to `mod4`, `modifier`, `modifier 1` to `modifier 4`, `modifier1` to `modifier4`, `modifiers`; at most four columns, or one with modifiers separated by spaces |
| State | `state` |
| Units | `qty`, `quantity`, `unit`, `units` |
| ZIP code | `postal code`, `zip`, `zip code`, `zipcode` |

Dates are `YYYY-MM-DD`, `MM/DD/YYYY`, `M/D/YYYY` or `YYYYMMDD`. The ZIP column is the ZIP code that prices the line, as in the worksheet.

**Spreadsheets.** A spreadsheet app that opens a CSV file directly may drop a ZIP code's leading zero or read a code as a number. Import a downloaded CSV instead, with the code, modifier and ZIP code columns set to text. The JavaScript Object Notation (JSON) downloads keep codes, modifiers and ZIP codes as strings.

## 837P files

**Compatibility.**

- Reads the 837 professional claim of implementation `005010X222A1`, the one CMS's companion guides name for Medicare ([S1](#sources-and-field-rules)). 837I files are [read too](#837i-files); an 835 remittance is refused with a message until release R4.
- Reads only the fields [listed below](#field-rules); everything else is skipped and never kept.
- One interchange per file, with one functional group, as Medicare requires (S1).
- Prices Level II HCPCS lines with the payment systems this release supports. Physician fee schedule pricing arrives in release R2. Lines with Current Procedural Terminology (CPT, HCPCS Level I) codes need licensed CPT content enabled by an Admin ([data licensing](data-licensing.md#cpt-content)); otherwise they are flagged.
- Not read yet, so never used: the rendering provider's taxonomy, which physician fee schedule pricing reads in release R2, the rendering provider's identifier, and national drug code quantities (drug lines use the HCPCS units).

**Claims that cannot be priced.** A claim with no service lines, more than 50 lines, a line without a professional service, a code or modifier of the wrong shape, a malformed charge, unit count or date (including a range whose first date is after its second), units counted other than as units or minutes, a line without a date of service, or a service facility or pickup address without a usable ZIP code is skipped and listed with its position and reason; the rest of the file continues. A line counting anesthesia minutes is flagged, because this release does not price anesthesia.

**Out of scope.** Breaking B is not an EDI validator or clearinghouse. It does not check full conformance with the Health Insurance Portability and Accountability Act (HIPAA) transaction standards (the Workgroup for Electronic Data Interchange (WEDI) Strategic National Implementation Process (SNIP) levels) and produces no acknowledgment files (999, 277CA). It checks the envelopes, counts and control numbers it needs to read the file safely.

## 837I files

**Compatibility.**

- Reads the 837 institutional claim of implementation `005010X223A2`, the one CMS's companion guide names for Medicare (S9), with the same envelope checks as an 837P file.
- Prices hospital outpatient bills only: type of bill 13x. A claim with any other type of bill, inpatient (11x) included, is skipped with its position and a message saying so, until a payment system supports it (EDI-02).
- Every line takes the setting **Hospital outpatient department** and the hospital's CMS Certification Number (CCN): the one CMS's outpatient Provider Specific File lists for the billing provider's National Provider Identifier (NPI) on the line's date. Where it lists none or several, the line waits for review and asks for the CCN; review shows the CCN for every line and can change it. The user confirms a CCN found this way, so the job waits in review even when the upload asks for `priceAll=true`; **Price all** from review confirms it ([ADR 0039](adr/0039-opps-pricing.md)). The NPI itself is never kept.
- The claim's lines are priced together under the hospital outpatient prospective payment system ([OPPS](payment-systems/opps.md)), so packaging spans the claim's dates. A line that cannot be priced, such as one with a modifier the code set does not list, or a Level I line while CPT content is off, withholds the hospital's estimates that depend on it (EDI-07). Such a line could be a comprehensive service, which packages every service on the claim but its exclusions, or an inpatient-only procedure, which leaves every other service on its date unpaid. So the claim's other hospital estimates are withheld, apart from the excluded services, such as drugs with status indicator G, on dates that have neither a held line nor an inpatient-only procedure, since the held line could be the comprehensive service that lets that procedure's date be paid (unless the held line carries modifier CA, which makes one payment for the whole claim), and items the OPPS never pays separately. A code addendum B does not list is left to its own payment system, as when the claim is priced whole. Practitioners' estimates and the hospital's other claims are priced.
- The revenue code is checked and not kept: no rule in this release prices by it. A line with a revenue code and no HCPCS code is an uncoded line. CMS spreads the cost of such a line, where its revenue code has status indicator N, over the claim's separately paid services to work out outlier payments (S17), which this release does not calculate, so no estimate uses it: it is read and left out, the other lines keep their numbers in the file, and it does not count toward the 50 lines. A line counting days, or giving a Health Insurance Prospective Payment System (HIPPS) rate code, is flagged as not priced.
- Not read, so never used: statement dates, condition, occurrence and value codes, diagnoses, attending and other physicians, and national drug code quantities.

**Claims that cannot be priced.** Besides the 837P reasons that apply: a type of bill other than 13x or a missing one, no line with a HCPCS code, a line without an institutional service, a malformed revenue code, a code qualifier other than HCPCS or HIPPS, more than one decimal place in the units, a date range on a line, or a professional service in an institutional claim.

## Sources and field rules

The reader is Breaking B's own, as [architecture decision record (ADR) 0010](adr/0010-edi-parser.md) records. Every rule it applies comes from one of these public CMS documents, read for this release, and is described here in the project's own words. No X12 implementation guide, data dictionary, schema, code list, sample file or third-party parser was used. Copyright protects expression, not a functional format (17 U.S.C. § 102(b)), and HIPAA adopts these transactions as standards.

| Source | Document |
| --- | --- |
| S1 | [CMS 837P companion guide 10.0](https://www.cgsmedicare.com/pdf/edi/837p_compguide.pdf), August 2026, from Medicare contractor CGS; its tables were also checked in [the same guide, 9.0](http://www.wpshealth.com/resources/files/med_b_837p_companion.pdf), August 2026, from contractor WPS |
| S2 | [Common Electronic Data Interchange (CEDI) 837P companion guide 5.7](https://cedi.wellpointfederal.com/documents/20124/298626/837P_CG_CEDI.pdf/53f5c638-c6c9-7da4-8969-497f16f136c2?t=1673042055965), October 2026, for the durable medical equipment contractors |
| S3 | [CMS Pub. 100-20, Transmittal 704](https://www.cms.gov/Regulations-and-Guidance/Guidance/Transmittals/downloads/R704OTN.pdf), Change Request 6940, May 14, 2010 |
| S4 | [CMS X12N 275 companion guide 2.0](https://www.cms.gov/files/document/x12-275-health-claim-services.pdf), February 29, 2024 |
| S5 | [Claims Processing Manual, chapter 15](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c15.pdf), section 30.1.2 |
| S6 | [Claims Processing Manual, chapter 20](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c20.pdf), sections 10, 160.1 and 210 |
| S7 | [CMS Pub. 100-04, Transmittal 2041](https://www.cms.gov/Regulations-and-Guidance/Guidance/Transmittals/downloads/r2041cp.pdf), Change Request 6947, August 31, 2010, chapter 1 sections 10.1.1 and 10.1.1.1 |
| S8 | [Claims Processing Manual, chapter 1](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c01.pdf), revision 13725 (April 10, 2026), sections 10.1.1, 10.1.1.1 and 70.1 |
| S9 | [CMS 837I companion guide 10.0](https://www.cgsmedicare.com/pdf/edi/837I_compguide.pdf), August 2026, from CGS |
| S10 | [CMS 835 companion guide 8.0](https://www.cgsmedicare.com/pdf/edi/835_compguide.pdf), August 2026, from CGS |
| S11 | [CMS Pub. 100-20, Transmittal 11535](https://www.cms.gov/files/document/r11535otn.pdf), Change Request 12784, August 5, 2022: the Combined Common Edits and Enhancements Module edits the Medicare contractors apply to 837P claims |
| S12 | [Claims Processing Manual, chapter 26](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c26.pdf), items 24A, 24B and 32 of the CMS-1500 form |
| S13 | [CMS-1500 crosswalk to 837P loops and segments](https://med.noridianmedicare.com/web/jeb/topics/claim-submission/cms-1500-crosswalk-emc-loops-segments), from Medicare contractor Noridian, updated April 23, 2024 |
| S14 | [Claims Processing Manual, chapter 25](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c25.pdf), revision 12423 (December 20, 2023), form locators 4, 42, 44, 45 and 46 of the CMS-1450 form |
| S15 | [CMS-1450 paper claim to electronic claim crosswalk (5010)](https://medicare.fcso.com/edi/edi-cms-1450-paper-claim-electronic-claim-crosswalk-5010), from Medicare contractor First Coast, January 14, 2026 |
| S16 | [837I version 5010A2 to CMS-1450 crosswalk](https://www.cgsmedicare.com/pdf/asc_837i_5010a2_2014.pdf), from Medicare contractor CGS, revised December 14, 2016 |
| S17 | [Claims Processing Manual, chapter 4](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c04.pdf), revision 13799 (May 28, 2026), sections 10.7.1 and 61.1: uncoded revenue code lines, whose cost, with revenue code status indicator N, counts toward outlier payments |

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
| `GS08` `005010X221A1` | An 835 remittance file: refused with a message until release R4 | S10 |
| `GE01` | The number of transactions | S3 |
| `ST01` | Must be `837` | S1; S2 Figure 3 |
| `ST02`, `SE02` | The transaction control number: 4 to 9 characters, unique in the interchange, the same in both | S1 Table 7; S3 |
| `ST03` | The same implementation as `GS08` | S2 Figure 3 |
| `SE01` | The number of segments from `ST` to `SE`, both included | S2 Figure 3; S3 |
| `HL` | Starts a level: the billing provider or the subscriber. Ends the claim before it. A patient level, which Medicare never receives, gives its claims no patient address | S2 Figure 3; S1 Table 6 |
| `NM101` `85` | The billing provider; its `N4` follows | S2 Figure 3; S1 Table 12 |
| `NM101` `IL` | The subscriber, who for Medicare is always the patient: no patient level is sent | S1 Table 6; S2 Figure 3 |
| `NM108` `MI`, `NM109` after `NM1*IL` | The Medicare Beneficiary Identifier: 11 positions in the format S1 gives. Held in memory to link claims, never kept; any other value links nothing | S1 Table 16; S13 item 1A |
| `DMG01` `D8`, `DMG02` after `NM1*IL` | The subscriber's birth date, as `CCYYMMDD`. Held in memory to link claims, never kept | S1 Table 17; S2 Figure 3; S13 item 11A |
| `NM108` `XX`, `NM109` after `NM1*85` | The billing provider's National Provider Identifier (NPI), ten digits. Held in memory to link claims, never kept | S2 Figure 3; S13 item 33A |
| `N402`, `N403` after `NM1*IL` | The patient's state and ZIP code, which price equipment | S2 section 6; S6 |
| `N403` after `NM1*85` | The billing provider's ZIP code, where the service was performed when the claim names no service facility; `9998` in the last four digits means they are not known | S1 Table 12; S7 |
| `NM101` `77` and its `N403` | The service facility's ZIP code, nine digits where CMS requires them: before the claim's first `LX` for the claim (loop 2310C), after it for that line (2420C), which takes precedence | S11 edits 2310C and 2420C; S8 section 10.1.1.1; S12 item 32; S13 |
| `NM101` `PW` and its `N403` | The ambulance pickup point's ZIP code: for the claim (2310E) or for a line (2420G), which takes precedence | S11 edits 2310E and 2420G; S5 |
| `NM1` and `N4` with other entity codes after `CLM` | Skipped, such as the drop-off point (`45`) | S11 |
| `CLM01` | The claim control number, to match results to claims | S1 Table 19 |
| `CLM05-1` | The claim's place of service, used for a line that gives none | S11 edit 2300.CLM05-1; S12 item 24B; S13 |
| `LX` | Starts a service line | S2 Figure 3 |
| `SV101-1` | Must be `HC`: the code is a HCPCS code | S1 Table 35; S2 Figure 3 |
| `SV101-2` | The code | S1 Table 35; S2 Figure 3 |
| `SV101-3` to `SV101-6` | Up to four modifiers, in their positions | S1 Table 35; S2 Figure 3 |
| `SV102` | The line charge, at most 99,999.99, with at most two decimal places. S1 requires more than 0; a zero charge is read anyway, so its charge review flags it | S1 Table 35 and section 7.2 |
| `SV103` | `UN` units or `MJ` anesthesia minutes | S1 Table 35 |
| `SV104` | The units or minutes, at most 9,999.9 | S1 Table 35 |
| `SV105` | The line's place of service, which takes precedence over the claim's | S1, the note before Table 21; S11 edit 2400.SV105; S12 item 24B; S13 |
| `DTP01` `472`, `DTP02` `D8`, `DTP03` | The line's date of service, as `CCYYMMDD` | S1 Table 40; S2 Figure 3; S11 |
| `DTP02` `RD8`, `DTP03` | A range, as `CCYYMMDD-CCYYMMDD`, whose first date is not after the second. Priced on the first date, which Medicare takes as the line's date of service, with `SV104` counting the services in it | S11 edits 2400.DTP03; S8 section 70.1; S6 section 210; S12 item 24A |
| `PRV01` `PE`, `PRV02` `PXC`, `PRV03` | The rendering provider's taxonomy, for the claim (2310B) or a line (2420A). Read from release R2, which prices by provider type | S11 edits 2310B and 2420A; S13 |

In an 837I file, the envelope, `HL`, `NM1*IL`, `DMG` and `N4` rules above apply as written, with these differences and additions:

| Segment or element | How Breaking B uses it | Source |
| --- | --- | --- |
| `NM108` `XX`, `NM109` after `NM1*85` | The billing provider's NPI: matched to the hospital's CCN in CMS's outpatient Provider Specific File, and held in memory to link claims; never kept | S15 form locator 56; S16 form locator 56 |
| `N403` after `NM1*85` | The billing provider's ZIP code; `9998` in the last four digits means they are not known | S9 Table 9 |
| `NM101` `77` and its `N403`, before the first `LX` | The service facility's ZIP code (2310E), where the service was performed. An 837I has no line-level service facility | S9 Table 18 |
| `NM109` after `NM1*IL`, `DMG02` | The Medicare Beneficiary Identifier, in the same format as for 837P, and the birth date: held in memory to link claims, never kept | S9 Table 11; S15 form locator 10 |
| `CLM01` | The claim control number | S9 Table 13; S16 form locator 3a |
| `CLM05-1` | The type of bill's facility type and classification: `13`, a hospital outpatient bill, is priced; any other is skipped. Its frequency is in `CLM05-3`, which is not used | S14 form locator 4; S15 form locator 4; S16 form locator 4 |
| `LX` | Starts a service line | S9 Table 23 |
| `SV201` | The revenue code, four digits: checked, not kept | S14 form locator 42; S16 form locator 42 |
| `SV202` empty | An uncoded line: left out, since only outlier payments use its cost | S17 |
| `SV202-1` | `HC` for a HCPCS code; `HP` for a HIPPS rate code, which is flagged as not priced | S9 Table 23; S16 form locator 44 |
| `SV202-2` | The code | S9 Table 23; S16 form locator 44 |
| `SV202-3` to `SV202-6` | Up to four modifiers, in their positions | S9 Table 23; S14 form locator 44 |
| `SV203` | The line charge, with at most two decimal places. S9 requires more than 0; a zero charge is read anyway, so its charge review flags it | S9 Table 23; S16 form locator 47 |
| `SV204` | `UN` units, or `DA` days, which are flagged as not priced | S15 form locator 46 |
| `SV205` | The units: more than 0, at most 999,999.9, with at most one decimal place | S9 Table 23; S14 form locator 46; S16 form locator 46 |
| `DTP01` `472`, `DTP02` `D8`, `DTP03` | The line's date of service, as `CCYYMMDD`. An outpatient bill gives one date for each line, so a range skips the claim | S14 form locator 45; S15 form locator 45; S16 form locator 45; S9 Table 23 |
| `SV1` in an 837I claim, `SV2` in an 837P claim | Skips the claim | S9; S1 |

## Which ZIP code prices a line

Medicare prices most services by where they were performed, equipment by the patient's permanent residence and ambulance by the pickup point ([ADR 0027](adr/0027-claim-locations.md)). An 837P claim keeps each of these ZIP codes, and each line takes the one its payment system needs. An 837I claim keeps the same ones but the pickup point, and names its service facility for the claim only (2310E, S9 Table 18):

- **Where the service was performed.** The line's own service facility (2420C), else the claim's (2310C), else the billing provider's address, since the service facility address is sent only where the service was performed elsewhere (S7, S8). For the 5010 claim, CMS prices by the service location on the claim whatever the place of service, so a service in the patient's home (`12`) takes the home address the claim gives (S8 section 10.1.1). A home service whose claim gives no service facility address is never priced at the billing provider's office: it gets the patient's state, which prices it only where every ZIP code in the state has the same amount; otherwise it is flagged.
- **Equipment.** Where the patient lives: the subscriber's ZIP code and state (S2, S6), whatever the place of service. With the ZIP code, the rural amount and former bidding areas apply. Without it, the state prices the line only where the item has neither there; otherwise the line is flagged.
- **Ambulance.** The line's own pickup point (2420G), else the claim's (2310E) (S11). Without one the line is flagged.
- **Other lines**, such as drugs, are not priced by location, so no ZIP code is used for them.
- **Lines whose payment system is not known yet**: lines whose code or modifier waits for review, Level I lines while CPT content is off, and lines that could not be checked. They keep only the patient's state until review fixes them.

A line priced on a state alone carries the label that the exact location was not confirmed. Nine-digit ZIP codes are kept, except a `9998` extension, which means unknown; ZIP codes are looked up in CMS's ZIP code files for the date of service. The ZIP codes are kept with the job's other inputs for as long ([ADR 0009](adr/0009-upload-privacy.md)), so a line corrected in review is located again (see [Review](#review)).

In a CSV, the ZIP code column is the one that prices the line. An 837I line's hospital outpatient payment is priced by the hospital's CCN, never the area a ZIP code lies in ([ADR 0041](adr/0041-zip-code-areas.md)), so a line without a confirmed CCN stays flagged; its other estimates that need a location take the service facility's ZIP code, else the billing provider's.

Bulk jobs do not price the ambulatory surgical center (ASC) payment system: a CSV file has no setting column, and an 837P place of service is not mapped to the setting ([open item 66](open-items.md)). An ASC's own 837P claim, place of service `24`, is priced as for any other place of service, without the setting the place of service implies ([open item 56](open-items.md)).

## Claims linked in a file

Some rules span claims: a date of service medically unlikely edit (MUE) sums a code's units for the same provider or supplier, beneficiary and date, and denies the units on the current claim above the limit ([coding edits](payment-systems/coding-edits.md#effects-cms-documents)). In an 837 file, while it is read, Breaking B matches each claim's patient, by Medicare Beneficiary Identifier and birth date, and its billing provider, by NPI. Only numbers that count from 1 within the job are kept, never the identifiers ([ADR 0009](adr/0009-upload-privacy.md#linking-claims)).

- **Linked.** A claim's date of service MUEs count the lines of earlier claims in the file with the same patient and billing provider numbers, as they stand after review, with all their units, including units an edit denied there, since CMS says the units reported are summed (open item 62). A line marked as an assistant at surgery's (AS or a confirmed assistant modifier) is another provider's, and is not counted with a line that is not. Claims are taken in file order, since the order the contractor would process them in is not known. The check names the claims and lines it counted. Each claim keeps its own results.
- **Denied across claims.** For a supplier's claims, the billing provider is the supplier, so units above the limit are denied on the later claim. For a practitioner's claims, the rendering provider is not read and one billing provider can bill for several clinicians: the finding is undetermined and the amounts are before edits.
- **Not linked.** A claim with no identifier in the Medicare format, or no billing NPI, and every claim whose identifier the file gives with different birth dates, is linked to nothing; its date of service MUEs report `claims_not_linked`.
- **Outside the file.** Claims Breaking B cannot see still count, so a check within the limit stays `partially_checked` with `requires_claim_history`.

A CSV file has no patient or provider fields, so its claims are not linked.

## Review

![The Review section of a bulk job: Price all, and claim 1 flagged because its cane line needs a ZIP code, with Edit claim.](screenshots/job-review.png)

Flagged claims are listed first, each line with its reason. **Edit claim** opens the claim's lines for editing, on the job page rather than in a worksheet ([ADR 0028](adr/0028-job-review.md)). It asks for the rental month, or the number of patients on a shared ambulance trip, only where a line needs one, since no file carries them. **Save edits** checks the lines again and keeps a line's original values beside the new ones while they differ; the place of service stays as read. An 837I job's review lists every claim, flagged or not, each line with the CCN found for the billing provider's NPI; **Price all** confirms them, and **Edit claim** shows a **Hospital CCN** column to change one. The line keeps its setting. An 837 line is located again for its payment system and date from the ZIP codes its claim kept, so correcting a code from equipment to ambulance, or the reverse, needs no ZIP code; a ZIP code or state the reviewer types instead is kept, and a value outside the worksheet's rules is refused field by field. Whether a line still needs a value is the pricing engine's decision: a month modifier gives the rental month, and a state alone prices equipment only where the state has no rural amount and no former bidding area. **Price all** prices every claim. Lines still flagged are listed with their reason in the results, and nothing that depends on them is estimated.

![An 837I outpatient file's synthetic claim in review, being edited, with the Hospital CCN column prefilled from the billing provider's NPI.](screenshots/job-review-837i.png)

Skipped claims are listed with their position and reason, a page at a time, in review and once the job is complete; **Skipped claims (CSV)** downloads them all. When every claim is skipped, the file is refused, and the message names the first five positions and reasons, since a refused job keeps nothing.

## Results and downloads

![A complete bulk job's summary: status bars for priced lines, lines with no estimate, and flagged and skipped claims, allowed totals per payment system with the lines each includes, marked as subtotals because two lines have no allowed amount, and counts by reason code with its text and by charge review.](screenshots/job-summary.png)

- **Summary.** Lines priced and with no estimate, claims flagged and skipped, each labeled as lines or claims. A bar filters the table to its status. Allowed totals per payment system and date basis follow, with estimates as of a reference date totaled apart for each reference date. Each says how many of its lines it includes, and is complete only when no line it could include lacks an allowed amount; otherwise it is a subtotal ([pricing explanations](pricing-explanations.md#reading-the-result)), and filtering by reason code finds the lines it leaves out. Totals add allowed amounts only: the Medicare and patient shares depend on each patient's deductible, which cannot be drawn down across claims because nothing identifying the patient is kept ([ADR 0009](adr/0009-upload-privacy.md)). Counts by reason code, with the catalog's general text for the code ([reason codes](reference/reason-codes.md)), and by charge review follow.
- **Lines.** One row per service line, flagged claims first, with the CSV download's column names, paged with filters by status, flag and reason code. A hospital outpatient line whose OPPS estimate is withheld is priced if it keeps a physician fee schedule facility estimate; its OPPS estimate then shows each amount as unavailable, with the reason, and none of the labels or math the amounts would have had; the row gives that reason, so the counts by reason code include it. A line still flagged for its CCN when the job is priced is withheld this way, with the flag as the reason. **Open claim in the worksheet** copies a claim into the worksheet as a separate estimate, kept in that page's memory and marked as imported ([pricing explanations](pricing-explanations.md#the-worksheet)).
- **Downloads**, available once the job is complete, which never change or delete it: lines as CSV, a summary CSV, the full result as JSON, with each line's steps on request, and lines as newline-delimited JSON (NDJSON). A CSV cell that a spreadsheet would run as a formula starts with `'`. The charge review comes with its reason, such as _Not compared: no charge supplied_. A line priced on its date keeps that estimate in the CSV and the table, with **Priced as of** empty, even when the provisional estimate you asked for adds what its date lacks, such as the Medicare and patient shares; the JSON downloads hold both. Where a physician fee schedule line has an estimate per setting or per qualifying Alternative Payment Model (APM) participant status, the CSV, the table and the job totals show the non-facility, not-qualifying estimate, named in the CSV's **Setting** and **Qualifying Alternative Payment Model participant** columns and in the table's **Payment system** column; the JSON downloads hold every estimate.

## Limits

| Limit | Value | Basis |
| --- | --- | --- |
| File size | 100 megabytes (MB) | Design value; larger files are split into several jobs |
| Claims per file | 50,000 | Design value |
| Lines per claim | 50 | The most lines priced together in any request. An 837I claim may have up to 449 (S9 Table 23); a longer one is skipped ([open item 78](open-items.md)) |
| Segments per 837 file | 10,000,000 | Measured: a synthetic file at the size and claim limits holds 5,750,017 segments, 17 characters each on average |
| Characters per segment or CSV row | 4,096 | Design value; the longest segment of that file, its interchange header, has 106. A longer CSV row, counted as it streams, refuses the file however many fields it has |
| Jobs and data loads per identity | 10 an hour | Design value, shared with data loads |

The reader keeps one claim in memory at a time and builds no tree of levels, so nesting cannot grow it; to link claims, it also holds one identifier for each distinct patient and billing provider until the file is read. `tests/BreakingB.Api.Tests/UploadLimitTests.cs` streams a synthetic 837P file at the limits, 50,000 claims of 38 drug lines (about 98 MB), and `make budgets` checks it. Measured in the development container (16 processors) on 2026-12-10: the reader's live memory grew by at most 21 kibibytes (KiB) over that file, and the upload was read, checked and stored in 173.5 seconds, with the test process's working set peaking at 423 mebibytes (MiB). A page of results from a job at the limits, 1,900,000 lines, took 4 to 22 milliseconds, flagged claims first, near the end, or filtered by status. A body that declares no length is cut off past 100 MB, and the job is refused. A worker renews its 60-second lease after each batch of 100 claims it prices and publishes, never during a batch; how long a batch takes is not measured yet, and a batch that outlasts the lease is priced again by the next worker, up to three attempts in all. A file this size stays in Reading (`validating`) until the reading finishes, so a reverse proxy in front of the API must pass the request body through as it arrives and allow several minutes for the response ([open items](open-items.md#decisions)).

## Privacy

The file is streamed through memory and never written to disk or Blob Storage. Only the pricing inputs [ADR 0009](adr/0009-upload-privacy.md) lists are kept, in the database, encrypted at rest, until **Delete job** or the end of retention (24 hours by default, `bulkJobHours` in [settings](reference/settings.md#retention)). The claim control number is treated as protected health information (PHI). Nothing from an upload reaches logs, telemetry, artificial intelligence (AI) or web lookup, and _Ask about this price_ offers only general questions for imported values. Each identity sees only its own jobs; Admins see job health without claim inputs or results.

## Related

- [REST API](api.md#bulk-jobs)
- [ADR 0009: What is kept from uploads](adr/0009-upload-privacy.md)
- [ADR 0010: In-house EDI reader](adr/0010-edi-parser.md)
- [Data licensing](data-licensing.md)
- [Known limitations](known-limitations.md)
- [Open items](open-items.md)
- [Pricing explanations](pricing-explanations.md)
- [Threat model](security/threat-model.md)
