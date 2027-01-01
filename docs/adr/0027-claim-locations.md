# 0027: Where an 837P line is priced

- **Status:** Accepted
- **Date:** 2026-12-10
- **Affected scope:** EDI-01, EDI-04, EDI-12, BULK-01, BULK-05; B9, C1

## Context and problem statement

This record supersedes the "Which ZIP code" decision in architecture decision record (ADR) [0009](0009-upload-privacy.md#which-zip-code), which left open where an 837 professional claim (837P) gives the patient's residence and the ambulance pickup point, and which fallback applies when the service facility's ZIP code is absent (EDI-12). Electronic data interchange (EDI) rules may come only from permitted public sources (EDI-04). B9 first read the CMS and contractor companion guides, which settled the patient's state but not the facility address, the pickup point, date ranges or which place of service wins. Until those were settled, many lines waited for a ZIP code entered by hand, which does not scale to large files.

A second search found public CMS documents that settle them ([sources](../bulk-and-edi.md#sources-and-field-rules)):

- **S11**, the edits Medicare contractors apply to every 837P. The service facility is the `NM1` loop with entity code `77`, for the claim (2310C) or a line (2420C), and its ZIP code must be valid, with nine digits where CMS requires them. The ambulance pickup point is entity code `PW`, for the claim (2310E) or a line (2420G); a line's pickup loop requires the claim's. The rendering provider's taxonomy is `PRV` with `PE` and `PXC` (2310B, 2420A). A range of dates is `RD8` with `CCYYMMDD-CCYYMMDD`, and CMS validates its codes on the first date.
- **S8**, Claims Processing Manual chapter 1. Section 10.1.1 prices physician fee schedule and anesthesia services by the ZIP code where the service was performed. For the 5010 claim it requires that address whatever the place of service and prices by it, leaving the older rule of using the beneficiary's address on file for a home service to 4010A1 claims. Section 10.1.1.1 prices by the claim's service facility unless a line gives its own, in which case that line uses its own. That text names the 4010A1 loops, and the 5010 text defers to "the appropriate entry on the claim"; S11 names both 5010 loops as the service facility location, so Breaking B applies the same precedence to them. Section 70.1 takes a professional line's first date as its date of service, equipment included.
- **S12** and **S13**. The CMS-1500 form asks for a place of service for each service (item 24B), which the 837P gives as `SV105` for a line and `CLM05-1` for the claim. A series of identical services has a first and last date, with the units counting them (item 24A).

## Considered options

1. **Keep the ZIP codes where each payment system can be priced for each claim, and locate each line once its payment system is known.** Uses only what the sources establish, and lets a line corrected in review be located again.
2. **Keep only the ZIP code that prices each line.** Smaller, but a code corrected in review can move a line to a payment system priced elsewhere, and its ZIP code is gone.
3. **Keep only the payment locality and rural status worked out from each ZIP code.** Holds less, but CMS's ZIP code files change by date, so a corrected date or code still needs the ZIP code.

## Decision outcome

**Option 1.**

| Payment system | Priced by | From an 837P |
| --- | --- | --- |
| Drugs, laboratory | None | None |
| Physician, anesthesia, contractor schedule, surgical center, and others priced where the service was performed | Where the service was performed | The line's service facility (2420C), else the claim's (2310C), else the billing provider's address. A service in the patient's home (place of service `12`) with no service facility address gets the patient's state, never the billing provider's address, and waits for its ZIP code in review, since no physician amount is for a state |
| Equipment | The patient's permanent residence | The subscriber's ZIP code and state, whatever the place of service |
| Ambulance | The pickup point | The line's pickup point (2420G), else the claim's (2310E) |
| Hospital outpatient | The hospital | Its identifier instead (R3) |

- **Place of service.** The line's (`SV105`), else the claim's (`CLM05-1`).
- **Dates.** A range is priced on its first date. That the fee schedule of the first date applies is Breaking B's inference from S8 section 70.1 and S11; no sentence read says so.
- **No location.** A line without the ZIP code its payment system needs is priced on a state only where the engine finds every ZIP code in it has the same amount, and its result carries the label `state_amount`, that the exact location was not confirmed. Otherwise the line is flagged for review. For equipment this is the engine's existing rule; for the physician fee schedule, C1 adds it.
- **Kept per claim.** The patient's state and ZIP code, the service location's ZIP code with whether it is the billing provider's, and the pickup ZIP code; a line keeps only its own service facility and pickup ZIP codes. Nine digits are kept, except a `9998` extension, which means unknown. CMS's ZIP code files for the date of service decide the locality; for the physician fee schedule and anesthesia they include the ZIP codes that span localities and need all nine digits (S8 section 10.1.1.1 D), which C1 prices.
- **Review.** A line is located again from the claim's ZIP codes whenever review saves it, for its corrected code and date, unless the reviewer types a different ZIP code or state, which is kept.
- **Never another party's ZIP code.** The billing provider's address never prices equipment or ambulance, nor a home service. A billing provider without an address never takes the previous one's. A patient level, which Medicare never receives (S1), gives its claims no patient address. A line whose payment system is not known yet keeps only the patient's state until review fixes it.
- **Unusable addresses.** A service facility or pickup address without a valid ZIP code skips its claim, as CMS rejects it (S11).
- **Taxonomy.** The rendering provider's taxonomy is not read until C1 prices by provider type, so nothing unused is kept.

### Consequences

- Good: every ZIP code that prices a line has a cited source, and most 837P lines are priced without anything entered by hand.
- Good: correcting a code or date in review needs no ZIP code.
- Bad: the job keeps up to three ZIP codes per claim, not one per line, for the job's retention ([ADR 0009](0009-upload-privacy.md)).
- Bad: the subscriber's address stands in for the patient's address on Medicare's file, which CMS uses for equipment; a claim cannot show where Medicare records the patient as living.

### Status of ADR 0009

This record replaces only ADR 0009's "Which ZIP code" decision; its other decisions stay in force, so ADR 0009 shows "Accepted; partly superseded by ADR 0027". ADR 0009's list of kept fields names the ZIP codes this record keeps.

## Related

- [ADR 0009: What is kept from uploads](0009-upload-privacy.md)
- [ADR 0028: Reviewing flagged claims on the job page](0028-job-review.md)
- [Bulk pricing and EDI](../bulk-and-edi.md#which-zip-code-prices-a-line)
