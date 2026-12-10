# Bulk pricing and EDI

Breaking B prices many claims at once from a comma-separated values (CSV) file or an electronic data interchange (EDI) 837 professional claim file (837P). Each file becomes a bulk job: it is read once, reviewed, priced by a worker in the background, and its results are downloaded. Bulk jobs need the User or Admin role, or the Batch client application role for programs.

HCPCS is the Healthcare Common Procedure Coding System. CMS is the Centers for Medicare & Medicaid Services.

## Contents

- [Adding a file](#adding-a-file)
- [CSV files](#csv-files)
- [837P files](#837p-files)
- [Sources and field rules](#sources-and-field-rules)
- [Which ZIP code prices a line](#which-zip-code-prices-a-line)
- [Review](#review)
- [Results and downloads](#results-and-downloads)
- [Limits](#limits)
- [Privacy](#privacy)
- [Related](#related)

## Adding a file

In the web app, open **Bulk jobs** in the footer, then drop a file on the page or use **Choose file**. Breaking B tells a CSV file from an 837P file by its content. **Include provisional estimates when requested-date pricing is incomplete** adds estimates as of a reference date where data for the date of service is missing (off by default).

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

Over the Representational State Transfer (REST) application programming interface (API), `POST /api/v1/jobs` takes the file as the request body; `priceAll=true` skips review ([REST API](api.md#bulk-jobs)). The body declares `application/edi-x12`, `application/octet-stream`, `text/csv` or `text/plain`, and is read by its content whichever it declares. Other media types and compressed bodies (any `Content-Encoding`) are refused with status 415; nothing is ever decompressed.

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

- Reads the 837 professional claim of implementation `005010X222A1`, the one CMS's companion guides name for Medicare ([S1](#sources-and-field-rules)). An 837 institutional file is refused with a message until release R3, and an 835 remittance until R4.
- Reads only the fields [listed below](#field-rules); everything else is skipped and never kept.
- One interchange per file, with one functional group, as Medicare requires (S1).
- Prices Level II HCPCS lines with the payment systems this release supports. Physician fee schedule pricing arrives in release R2. Lines with Current Procedural Terminology (CPT, HCPCS Level I) codes need licensed CPT content enabled by an Admin ([data licensing](data-licensing.md#cpt-content)); otherwise they are flagged.
- Not read yet, so never used: the rendering provider's taxonomy, national drug code quantities (drug lines use the HCPCS units) and dates of service given as a range. A range is flagged for the user to enter the date.

**Claims that cannot be priced.** A claim with no service lines, more than 50 lines, a line without a professional service, a code or modifier of the wrong shape, a malformed charge, unit count or date, units counted other than as units or minutes, or a line without a date of service is skipped and listed with its position and reason; the rest of the file continues. A line counting anesthesia minutes is flagged, because this release does not price anesthesia.

**Out of scope.** Breaking B is not an EDI validator or clearinghouse. It does not check full conformance with the Health Insurance Portability and Accountability Act (HIPAA) transaction standards (the Workgroup for Electronic Data Interchange (WEDI) Strategic National Implementation Process (SNIP) levels) and produces no acknowledgment files (999, 277CA). It checks the envelopes, counts and control numbers it needs to read the file safely.

## Sources and field rules

The reader is Breaking B's own, as [architecture decision record (ADR) 0010](adr/0010-edi-parser.md) records. Every rule it applies comes from one of these public CMS documents, read for this release, and is described here in the project's own words. No X12 implementation guide, data dictionary, schema, code list, sample file or third-party parser was used. Copyright protects expression, not a functional format (17 U.S.C. § 102(b)), and HIPAA adopts these transactions as standards.

| Source | Document |
| --- | --- |
| S1 | [CMS 837P companion guide 10.0](https://www.cgsmedicare.com/pdf/edi/837p_compguide.pdf), August 2026, from Medicare contractor CGS; its tables were also checked in [the same guide, 9.0](http://www.wpshealth.com/resources/files/med_b_837p_companion.pdf), August 2026, from contractor WPS |
| S2 | [Common Electronic Data Interchange (CEDI) 837P companion guide 5.7](https://cedi.wellpointfederal.com/documents/20124/298626/837P_CG_CEDI.pdf/53f5c638-c6c9-7da4-8969-497f16f136c2?t=1673042055965), October 2026, for the durable medical equipment contractors |
| S3 | [CMS Pub. 100-20, Transmittal 704](https://www.cms.gov/Regulations-and-Guidance/Guidance/Transmittals/downloads/R704OTN.pdf), Change Request 6940, May 14, 2010 |
| S4 | [CMS X12N 275 companion guide 2.0](https://www.cms.gov/files/document/x12-275-health-claim-services.pdf), February 29, 2024 |
| S5 | [Claims Processing Manual, chapter 15](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c15.pdf), section 30.1.2 |
| S6 | [Claims Processing Manual, chapter 20](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c20.pdf), sections 10 and 160.1 |
| S7 | [CMS Pub. 100-04, Transmittal 2041](https://www.cms.gov/Regulations-and-Guidance/Guidance/Transmittals/downloads/r2041cp.pdf), Change Request 6947, August 31, 2010, chapter 1 sections 10.1.1 and 10.1.1.1 |
| S8 | [Claims Processing Manual, chapter 1](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c01.pdf), section 10.1.1.1 |
| S9 | [CMS 837I companion guide 10.0](https://www.cgsmedicare.com/pdf/edi/837I_compguide.pdf), August 2026, from CGS |
| S10 | [CMS 835 companion guide 8.0](https://www.cgsmedicare.com/pdf/edi/835_compguide.pdf), August 2026, from CGS |

### Field rules

| Segment or element | How Breaking B uses it | Source |
| --- | --- | --- |
| `ISA` | The interchange header. Its 16 elements have fixed sizes, so every position is filled. The character after `ISA` separates elements; the last element is the component separator; the character after it ends every segment. The delimiters are the submitter's choice, never assumed | S1 section 6.1 and Table 3; S3; S4 |
| `ISA11` | The repetition separator | S1 Table 3 |
| `ISA13`, `IEA02` | The interchange control number, the same in both | S3 |
| `IEA01` | The number of functional groups | S3 |
| `GS`, `GE` | One functional group per interchange | S1 section 7.2 |
| `GS06`, `GE02` | The group control number, the same in both | S3 |
| `GS08` | Must be `005010X222A1` | S1 Table 4 |
| `GS08` `005010X223A2` | An 837 institutional file: refused with a message until release R3 | S9 |
| `GS08` `005010X221A1` | An 835 remittance file: refused with a message until release R4 | S10 |
| `GE01` | The number of transactions | S3 |
| `ST01` | Must be `837` | S1; S2 Figure 3 |
| `ST02`, `SE02` | The transaction control number: 4 to 9 characters, unique in the interchange, the same in both | S1 Table 7; S3 |
| `ST03` | The same implementation as `GS08` | S2 Figure 3 |
| `SE01` | The number of segments from `ST` to `SE`, both included | S2 Figure 3; S3 |
| `HL` | Starts a level: the billing provider or the subscriber. Ends the claim before it | S2 Figure 3 |
| `NM101` `85` | The billing provider; its `N4` follows | S2 Figure 3; S1 Table 12 |
| `NM101` `IL` | The subscriber, who for Medicare is always the patient: no patient level is sent | S1 Table 6; S2 Figure 3 |
| `N402` after `NM1*IL` | The patient's state, which prices equipment | S2 section 6; S6 |
| `N403` after `NM1*85` | The billing provider's ZIP code; `9998` in the last four digits means they are not known | S1 Table 12 |
| `N4` after `CLM` | Another address of the claim, so no ZIP code is taken from the file | S7 |
| `CLM01` | The claim control number, to match results to claims | S1 Table 19 |
| `CLM05-1` | The claim's place of service, shown when a line has none. Only an example places it (S2), so it decides no ZIP code alone: see [below](#which-zip-code-prices-a-line) | S2 Figure 3 |
| `LX` | Starts a service line | S2 Figure 3 |
| `SV101-1` | Must be `HC`: the code is a HCPCS code | S1 Table 35; S2 Figure 3 |
| `SV101-2` | The code | S1 Table 35; S2 Figure 3 |
| `SV101-3` to `SV101-6` | Up to four modifiers, in their positions | S1 Table 35; S2 Figure 3 |
| `SV102` | The line charge, at most 99,999.99, with at most two decimal places. S1 requires more than 0; a zero charge is read anyway, so its charge review flags it | S1 Table 35 and section 7.2 |
| `SV103` | `UN` units or `MJ` anesthesia minutes | S1 Table 35 |
| `SV104` | The units or minutes, at most 9,999.9 | S1 Table 35 |
| `SV105` | The line's place of service | S1, the note before Table 21 |
| `DTP01` `472`, `DTP02` `D8`, `DTP03` | The line's date of service, as `CCYYMMDD` | S1 Table 40; S2 Figure 3 |

Open questions the sources read do not settle are in [open items](open-items.md#decisions): the facility address loop, provider taxonomy, date ranges, claim against line place of service, and the ambulance pickup point.

## Which ZIP code prices a line

Medicare prices most services by where they were performed, equipment by the patient's permanent residence and ambulance by the pickup point ([ADR 0027](adr/0027-claim-locations.md)). From an 837P:

- **Where the service was performed.** A separate service facility address is sent only when the service was performed somewhere other than the billing provider's address (S7). So a claim with no other address after `CLM` is priced at the billing provider's ZIP code when the line's place of service (`SV105`) is absent or the same as the claim's (`CLM05-1`) and neither is the patient's home (`12`), which always needs the facility's address (S7). Which place wins when the two differ is in no source read, so such a line, and a claim with another address, takes no ZIP code from the file: the line is flagged for the user to enter it.
- **Equipment.** Priced in the patient's state, from the subscriber's address (S2, S6). Without it the line is flagged, and so is a line in a state where the item has a rural amount or a former bidding area, for the ZIP code where the patient lives. The billing provider's ZIP code is never used.
- **Ambulance.** No source read places the pickup point in an 837P (S5), so the line is flagged for its ZIP code.
- **Other lines**, such as drugs, are not priced by location, so no ZIP code is kept for them.
- **Lines whose payment system is not known yet**: lines flagged while the file is read, such as a date range, lines whose code or modifier waits for review, Level I lines while CPT content is off, and lines that could not be checked. They take no ZIP code from the file, and keep the patient's state, so a line fixed in review is never priced at a ZIP code meant for another party.

In a CSV, the ZIP code column is the one that prices the line.

## Review

![The Review section of a bulk job: Price all, and claim 1 flagged because its cane line needs a ZIP code, with Edit claim.](screenshots/job-review.png)

Flagged claims are listed first, each line with its reason. **Edit claim** opens the claim's lines for editing, on the job page rather than in a worksheet ([ADR 0028](adr/0028-job-review.md)). It asks for the rental month, or the number of patients on a shared ambulance trip, only where a line needs one, since no file carries them. **Save edits** checks the lines again and keeps a line's original values beside the new ones while they differ; the place of service stays as read, and a value outside the worksheet's rules is refused field by field. Whether a line still needs a value is the pricing engine's decision: a month modifier gives the rental month, and a state alone prices equipment only where the state has no rural amount and no former bidding area. **Price all** prices every claim. Lines still flagged are listed with their reason in the results, and nothing that depends on them is estimated.

Skipped claims are listed with their position and reason, a page at a time, in review and once the job is complete; **Skipped claims (CSV)** downloads them all. When every claim is skipped, the file is refused, and the message names the first five positions and reasons, since a refused job keeps nothing.

## Results and downloads

![A complete bulk job's summary: status bars for priced lines, lines with no estimate, and flagged and skipped claims, allowed totals per payment system with the lines each includes, marked as subtotals because two lines have no allowed amount, and counts by reason code with its text and by charge review.](screenshots/job-summary.png)

- **Summary.** Lines priced and with no estimate, claims flagged and skipped, each labeled as lines or claims. A bar filters the table to its status. Allowed totals per payment system and date basis follow, with estimates as of a reference date totaled apart for each reference date. Each says how many of its lines it includes, and is complete only when no line it could include lacks an allowed amount; otherwise it is a subtotal ([pricing explanations](pricing-explanations.md#reading-the-result)), and filtering by reason code finds the lines it leaves out. Totals add allowed amounts only: the Medicare and patient shares depend on each patient's deductible, which cannot be drawn down across claims because nothing identifying the patient is kept ([ADR 0009](adr/0009-upload-privacy.md)). Counts by reason code, with the catalog's general text for the code ([reason codes](reference/reason-codes.md)), and by charge review follow.
- **Lines.** One row per service line, flagged claims first, with the CSV download's column names, paged with filters by status, flag and reason code. **Open claim in the worksheet** copies a claim into the worksheet as a separate estimate, kept in that page's memory and marked as imported ([pricing explanations](pricing-explanations.md#the-worksheet)).
- **Downloads**, available once the job is complete, which never change or delete it: lines as CSV, a summary CSV, the full result as JSON, with each line's steps on request, and lines as newline-delimited JSON (NDJSON). A CSV cell that a spreadsheet would run as a formula starts with `'`. The charge review comes with its reason, such as _Not compared: no charge supplied_. A line priced on its date keeps that estimate in the CSV and the table, with **Priced as of** empty, even when the provisional estimate you asked for adds what its date lacks, such as the Medicare and patient shares; the JSON downloads hold both.

## Limits

| Limit | Value | Basis |
| --- | --- | --- |
| File size | 100 megabytes (MB) | Design value; larger files are split into several jobs |
| Claims per file | 50,000 | Design value |
| Lines per claim | 50 | The most lines priced together in any request |
| Segments per 837P file | 10,000,000 | Measured: a synthetic file at the size and claim limits holds 5,750,017 segments, 17 characters each on average |
| Characters per segment or CSV row | 4,096 | Design value; the longest segment of that file, its interchange header, has 106. A longer CSV row, counted as it streams, refuses the file however many fields it has |
| Jobs and data loads per identity | 10 an hour | Design value, shared with data loads |

The reader keeps one claim in memory at a time and builds no tree of levels, so nesting cannot grow it. `tests/BreakingB.Api.Tests/UploadLimitTests.cs` streams a synthetic 837P file at the limits, 50,000 claims of 38 drug lines (about 98 MB), and `make budgets` checks it. Measured in the development container (16 processors) on 2026-12-10: the reader's live memory grew by at most 21 kibibytes (KiB) over that file, and the upload was read, checked and stored in 173.5 seconds, with the test process's working set peaking at 423 mebibytes (MiB). A page of results from a job at the limits, 1,900,000 lines, took 4 to 22 milliseconds, flagged claims first, near the end, or filtered by status. A body that declares no length is cut off past 100 MB, and the job is refused. A worker renews its 60-second lease after each batch of 100 claims it prices and publishes, never during a batch; how long a batch takes is not measured yet, and a batch that outlasts the lease is priced again by the next worker, up to three attempts in all. A file this size stays in Reading (`validating`) until the reading finishes, so a reverse proxy in front of the API must pass the request body through as it arrives and allow several minutes for the response ([open items](open-items.md#decisions)).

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
