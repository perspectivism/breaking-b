# Part B drugs (PS-ASP)

How Medicare Part B pays for drugs priced from the average sales price (ASP), and how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) files. **Status: draft (Spec 2 A1).** Nothing here is implemented yet.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Payment formula](#payment-formula)
- [Units and discarded drugs](#units-and-discarded-drugs)
- [What the file does not say](#what-the-file-does-not-say)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-08.

| Ref | Source |
| --- | --- |
| S1 | [Medicare Part B Drug Payment Limit Files](https://www.cms.gov/medicare/payment/part-b-drugs/asp-pricing-files) |
| S2 | [Medicare Claims Processing Manual, chapter 17](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c17.pdf) |

## Release files

CMS publishes a payment limit file and a crosswalk from National Drug Codes (NDCs) to Healthcare Common Procedure Coding System (HCPCS) codes each quarter. S1 states a date beside each one and marks it preliminary, final or revised.

- **Revisions are normal.** The January, April and July 2026 payment limit files were all revised on 2026-12-07 (ING-22).
- **Preliminary files:** on 2026-12-08 the January 2027 files were preliminary. Whether to load them is an [open question](#open-questions).
- **Titles:** "Medicare Part B Payment Limit Files" in 2026, "ASP Pricing File" before. Separate "NOC Pricing File" links, for drugs without their own code, are not loaded.
- **Terms:** files since 2021 have direct links. Those for 2020 go through a license page, and those for 2005 to 2019 through one whose file path ING-21 does not accept, so an Admin would import them. The terms of each file are still to be recorded (ING-20).
- **Licensed codes:** the October 2026 payment limit file has 886 rows with the HCPCS Level II shape and 32 with the Level I (Current Procedural Terminology, CPT) shape. Level I rows are dropped at parse time without an accepted license (CPT-09).

Columns: code, short description, dosage, payment limit, coinsurance percentage, vaccine and blood limits with their average wholesale price (AWP) percentages, clotting factor and notes. The archive also lists drugs not payable under Part B because the manufacturer has no National Drug Rebate Agreement.

## Payment formula

1. **Allowed amount:** the payment limit times the billed units. Contractors carry three decimals through the line calculation, then round the line's final allowance to two (S2, 20.1).
2. **Coinsurance:** the file's percentage of the Medicare payment amount. It is 20 percent unless inflation-adjusted coinsurance applies (S2, 10.1); the October 2026 file has values below 20.
3. **Medicare payment:** the rest, subject to the deductible and sequestration (S2, 10.1).

The payment limit is generally 106 percent of ASP (S2, 20.1.2), already included in the published limit. It is national. Suppliers must accept assignment, so no balance billing applies (S2, 50).

## Units and discarded drugs

One unit is the dosage in the code's descriptor. S2 (10) states rounding up to the next unit for hospital outpatient billing.

The amount discarded from a single-dose container is paid on a separate line with modifier JW. Modifier JZ attests that nothing was discarded. JW is not permitted when one billing unit already covers the dose and the discarded amount (S2, 40).

## What the file does not say

A code's presence or absence does not indicate coverage (S1, S2). A drug not in the file can still be paid at a limit the contractor sets (S1); Breaking B shows it as unpriced (PS-03).

## Inputs, limits and validation

- **Inputs:** code, date of service, billed units, modifiers.
- **Needs claim information (PS-05):** the deductible met on earlier claims.
- **History:** quarterly files, every quarter from January 2005 (S1).
- **Validation:** CMS's published limits, with the rounding in S2. No independent CMS calculator was found.

## Open questions

1. Whether preliminary files load (ING-22 allows only final files for the upcoming year; that rule was written about proposed-rule files).
2. Payment when a line has the vaccine, blood or clotting factor columns filled, and the clotting factor furnishing fee.
3. Drugs billed to the durable medical equipment contractors, which S2 (20.1) says are still priced locally.
4. The coinsurance cap for insulin furnished through durable medical equipment.
5. The lesser-of rule for ASP-priced drugs.
6. One October 2026 row has a payment limit that reads as zero: treated as unpriced until explained (ING-05).

## Related

- [Ambulance fee schedule](ambulance.md)
- [DMEPOS fee schedule](dmepos.md)
- [Spec 2, section 6.2: CPT content modes](../../specs/02-application/spec.md#62-cpt-content-modes-licensed)
