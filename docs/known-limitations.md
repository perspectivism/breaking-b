# Known limitations

What Breaking B does not do. Each [payment system](payment-systems/README.md) lists its own limits.

- Estimates only, for Original Medicare Part B; no secondary payers.
- Rules needing claims history are reported, not guessed: for equipment, the months already rented, payments toward a purchase price, and the 36 months of oxygen.
- The $35 a month that insulin for a pump can cost the patient is counted on each line alone.
- Only some amounts can be compared with official ones: see [accuracy](accuracy.md), and [where it cannot be proven](specification/testing.md#where-accuracy-cannot-be-proven) with how each result says so.
- Percentages are rounded to the cent on each line, because no source states how Medicare rounds.
- Prices go back only as far as files the Centers for Medicare & Medicaid Services (CMS) still lists.
- Ambulance amounts come from files CMS calls informational.
- One contractor's schedule: First Coast's 2026 fees for Florida, Level II codes only ([contractor fees](payment-systems/contractor-fees.md)); other contractor-priced services stay unpriced.
- Uploaded files are read for pricing, not checked for conformance.
- A ZIP code CMS does not list is reported and never replaced by another one. You can price by state, typed as its two-letter abbreviation; counties and nearby ZIP codes are not offered yet.
- Without AI, search matches codes and the words of their descriptions; abbreviations and everyday words that no description uses are not matched. With AI, they are matched by meaning only as well as the embedding model allows ([search by meaning](search.md#by-meaning)).
- A request of more than 50 lines, over the Representational State Transfer (REST) application programming interface (API) or the Model Context Protocol (MCP), is refused; price more as a [bulk job](bulk-and-edi.md), which the MCP server does not offer.
- In a bulk job's 837 professional claim file, a claim with a separate service facility address, a line whose place of service differs from the claim's, and every ambulance line need their ZIP code entered in review, and date ranges, provider taxonomy and drug quantities are not read ([which ZIP code prices a line](bulk-and-edi.md#which-zip-code-prices-a-line)).
- A bulk job file holds at most 100 megabytes and 50,000 claims, and a file that large stays in Reading for minutes ([limits](bulk-and-edi.md#limits)).
- The web app builds a bulk job download in the browser's memory before saving it; the REST API streams it.
- A bulk job totals allowed amounts only; the Medicare and patient shares are per line, because nothing identifying a patient is kept to draw a deductible down across claims ([results](bulk-and-edi.md#results-and-downloads)).
- Web lookup, where an Admin turns it on, reads web pages (HyperText Markup Language, HTML), plain text and the text layer of Portable Document Format (PDF) files only; a page that `robots.txt` closes to Breaking B, or that is published only as a scan, yields no finding. Only findings checked on a CMS page, and prices checked on a hospital's own price file, are shared with other users; contractor findings stay with whoever ran the lookup ([web lookup](specification/ai.md#web-lookup)).
- A provider's price is verified only for hospitals, through the price file index federal rules require of them; other providers' prices are unverified leads at best.
- Breaking B makes no claim of compliance with the Health Insurance Portability and Accountability Act.
- Physician fee schedule and anesthesia estimates take the lines entered for a day as one practitioner's, and do not choose the facility or non-facility rate from a place of service: both are shown unless the setting is entered. A line whose multiple procedure, bilateral or charge reductions depend on another line's setting or qualifying status that is not entered is left unpriced until it is; where only the amount before the charge cap or the limiting charge would differ, the line is priced without a charge review or limiting charge. Lines with a Current Procedural Terminology (CPT) modifier that changes payment are not priced until an Admin confirms its rule ([decision 0021](adr/0021-payment-modifiers.md)); co-surgeons, team surgery, global surgery periods and the 2027 same-day and visit complexity rules are not applied ([physician fee schedule](payment-systems/physician-fee-schedule.md#how-breaking-b-prices-it), [anesthesia](payment-systems/anesthesia.md#how-breaking-b-prices-it)).
- Practitioner type, participation, qualifying Alternative Payment Model (APM) participant status and the Merit-based Incentive Payment System (MIPS) adjustment are entered for the whole worksheet or request, not per line, except that a line can override the APM status, in the worksheet and the API. Bulk jobs do not read them: their lines are priced for a participating physician with the status unknown, and their files, table and totals show the non-facility, not-qualifying estimate ([bulk results](bulk-and-edi.md)).
- Ambulatory surgical center (ASC) payments are priced only with the ASC setting and the center's core-based statistical area (CBSA) typed in, never from a ZIP code, and not in bulk jobs. Coding edits, quality reporting, terminated procedures, the device credit, non-opioid alternatives and screening that became diagnostic are reported, not applied ([ambulatory surgical centers](payment-systems/asc.md#how-breaking-b-prices-it)).
- Clinical laboratory tests are priced as paid on the fee schedule, each line alone. How a hospital's outpatient test is paid, and the conditions for a specimen collection fee, are reported on the estimate, not applied; the panel billing rule is not applied and the travel allowance is not priced ([clinical laboratory](payment-systems/clinical-lab.md#how-breaking-b-prices-it)).
- Coding edits see only the lines of one request: units on other claims for the same day are not counted, and a Level II modifier that bypasses a procedure-to-procedure edit is taken as justified. Outpatient hospital edits are not applied yet, and add-on code edits change no amount ([coding edits](payment-systems/coding-edits.md#limits)).
- One CPT license text is in force at a time: the one CMS showed most recently. If two CMS license pages ever showed different texts, accepting one would withdraw the other, and files behind the other page would wait.

## Related

- [Accuracy](accuracy.md)
- [Risks, assumptions and limitations](specification/risks.md)
- [Scope and exclusions](specification/scope.md)
