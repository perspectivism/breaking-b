# Part B drugs (PS-ASP)

How Medicare Part B pays for drugs priced from the average sales price (ASP), and how Breaking B prices them from the Centers for Medicare & Medicaid Services (CMS) files.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Payment formula](#payment-formula)
- [Influenza and COVID-19 vaccines](#influenza-and-covid-19-vaccines)
- [Pharmacy fees](#pharmacy-fees)
- [Insulin for a pump](#insulin-for-a-pump)
- [Units and discarded drugs](#units-and-discarded-drugs)
- [What the file does not say](#what-the-file-does-not-say)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

S1 and S2 retrieved 2026-12-08, and again with S9 on 2026-12-18; the rest 2026-12-09.

| Ref | Source |
| --- | --- |
| S1 | [Medicare Part B Drug Payment Limit Files](https://www.cms.gov/medicare/payment/part-b-drugs/asp-pricing-files) |
| S2 | [Medicare Claims Processing Manual, chapter 17](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c17.pdf) |
| S3 | [42 Code of Federal Regulations (CFR) 414.904](https://www.ecfr.gov/current/title-42/section-414.904) and [410.160](https://www.ecfr.gov/current/title-42/section-410.160) |
| S4 | [Medicare Claims Processing Manual, chapter 20](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c20.pdf) |
| S5 | [COVID-19 monoclonal antibodies](https://www.cms.gov/monoclonal) |
| S6 | [MLN4443820, Billing Medicare Part B for Insulin with New Limits on Patient Monthly Coinsurance](https://www.cms.gov/files/document/mln4443820-billing-medicare-part-b-insulin-new-limits-patient-monthly-coinsurance.pdf) |
| S7 | [Discarded Drugs and Biologicals – JW Modifier and JZ Modifier Policy, Frequently Asked Questions](https://www.cms.gov/Medicare/Medicare-Fee-for-Service-Payment/HospitalOutpatientPPS/Downloads/JW-Modifier-FAQs.pdf) |
| S8 | [Transmittal 12013, Change Request (CR) 13014](https://www.cms.gov/files/document/r12013cp.pdf) |
| S9 | [Vaccine Pricing](https://www.cms.gov/medicare/payment/part-b-drugs/vaccine-pricing) |

## Release files

CMS publishes a payment limit file and a crosswalk from National Drug Codes (NDCs) to Healthcare Common Procedure Coding System (HCPCS) codes each quarter. S1 states a date beside each one and marks it preliminary, final or revised.

- **Revisions are normal.** The January, April and July 2026 payment limit files were all revised on 2026-12-07 (ING-22).
- **Preliminary files** are not loaded; the final one that replaces them is. On 2026-12-08 the January 2027 files were preliminary.
- **Titles:** "Medicare Part B Payment Limit Files" in 2026, "ASP Pricing File" before. Separate "NOC Pricing File" links, for drugs without their own code, are not loaded.
- **Seasonal vaccines:** S1 also links each season's influenza and COVID-19 limits, a separate dataset (`seasonal-vaccines`) with the same columns ([below](#influenza-and-covid-19-vaccines)).
- **Terms:** files since 2021 have direct links. Those for 2020 go through a license page, and those for 2005 to 2019 through one whose file path ING-21 does not accept, so an Admin would import them. The terms are [recorded](../reference/dataset-inventory.md#part-b-drugs) (ING-20).
- **Licensed codes:** the October 2026 payment limit file has 886 rows with the HCPCS Level II shape and 32 with the Level I (Current Procedural Terminology, CPT) shape. Level I rows are dropped at parse time without an accepted license (CPT-09).

Columns: code, short description, dosage, payment limit, coinsurance percentage, vaccine and blood limits with their average wholesale price (AWP) percentages, clotting factor and notes. Where the vaccine or blood limit is filled, it equals the payment limit (October 2026), so only that is loaded. It also includes the furnishing fee for clotting factors (S2, 80.4.1), which the clotting factor column marks with a 1; the hospital rate for a drug bought [under the 340B program](opps.md#changes-in-2027) needs that mark.

Since April 2026 the archive also lists drugs not payable under Part B because the manufacturer has no Medicaid National Drug Rebate Agreement. CMS says the list is not complete. For the drugs on it, Medicare's payment is a known $0, and the trace cites the list's row.

## Payment formula

1. **Allowed amount:** the payment limit times the billed units. Contractors carry three decimals through the line calculation, then round the line's final allowance to two (S2, 20.1). Medicare pays on the lesser of that and the charge (S3, 414.904(a)).
2. **Coinsurance:** the file's percentage of the Medicare payment amount. It is 20 percent unless inflation-adjusted coinsurance applies (S2, 10.1); the October 2026 file has values below 20. Before April 2023 the files do not have it, and it was 20 percent. From then, without the file for the date of service, a supplied rate gives the allowed amount only: neither the coinsurance nor whether the deductible applies is known, so later lines show the deductible they draw only where that makes no difference.
3. **Medicare payment:** the rest, subject to the deductible and sequestration (S2, 10.1). Drugs listed at zero coinsurance are preventive: COVID-19 vaccines and monoclonal antibody products, and drugs that prevent human immunodeficiency virus (HIV) infection. They have no deductible either (S3, 410.160(b); S5).

The payment limit is generally 106 percent of ASP (S2, 20.1.2), already included in the published limit. It is national. Suppliers must accept assignment for drugs, so no balance billing applies (S2, 50), and the estimate does not label assignment as an assumption.

## Influenza and COVID-19 vaccines

CMS sets these vaccines' limits for a season, from August 1 to July 31, in its Seasonal Vaccine Price File. The July quarterly file still has the last season's limits, with a note to see the vaccine pricing page; October's has the new ones. For 2026-2027, all 15 rows equal those in the October 2026 and January 2027 files.

- A limit that starts after its quarter does replaces the quarterly one from its first day: August 1, or the date in the row's notes, such as August 27, 2026, for COVID-19 vaccines.
- Before that day, a COVID-19 vaccine keeps the quarterly limit. An influenza vaccine has none: last season's ended on July 31.
- Without the season's file, neither is priced in August or September. CMS posts the seasons before 2026-2027 only as PDF files (S9), which are not loaded.

Every row is a Level I code, so the file loads only under an accepted license (CPT-09). COVID-19 antibodies carry the same note but have no seasonal limit, and keep the quarterly one.

## Pharmacy fees

Medicare pays a pharmacy a fixed fee for supplying some drugs, beside the drug itself (S2, 80.7, effective 2006-01-01). The files do not have them; the amounts are in `data/rules/policy.json`.

| Code | For | Fee |
| --- | --- | --- |
| Q0510 | The first immunosuppressive prescription after a transplant, once | $50 |
| Q0511 | The first immunosuppressive, oral anti-cancer or oral anti-emetic prescription in 30 days | $24 |
| Q0512 | Each later one in the 30 days | $16 |
| G0333 | The first 30 days of inhalation drugs, once | $57 |
| Q0513 | Inhalation drugs for 30 days | $33 |
| Q0514 | Inhalation drugs for 90 days | $66 |

- The usual deductible and coinsurance apply. S2 requires assignment for drugs, not for these fees, so the estimate labels assignment as an assumption.
- Only Q0512 is paid for more than one unit. Among the lines entered, a second fee for the same days is refused, with the 7 days S2 allows before a refill. G0333 is for a patient's first inhalation drugs, so it is refused after any earlier fee for them, however long before.
- Every estimate says that earlier claims were not seen. Not checked: fees another pharmacy was paid, the limit of 12 a year, and that the drug is billed on the same claim.
- The claims go to a DME MAC, so units are checked against the DME supplier medically unlikely edits.

## Insulin for a pump

From July 2023, insulin furnished through durable medical equipment (DME) has no deductible, and the coinsurance for a month's supply is at most $35; Medicare pays the rest. Modifier JK (a month or less) or JL (three months) is required (S4, 140.1.1). Breaking B applies this to J1811, J1813 and J1817, as $35 or three times that, and gives no allowed amount without the modifier. For a date of service in May or June 2023, before the limit began, CMS accepted a month or less only, with JK, and returned a claim with JL as unprocessable (S8): Breaking B asks for JK then and refuses JL. The $35 and its start date are in `data/rules/policy.json`. These claims go to a DME Medicare Administrative Contractor (MAC) (S6), so their units are checked against the DME supplier medically unlikely edits (MUEs), not the practitioner edits ([coding edits](coding-edits.md#how-breaking-b-applies-them)).

The limit is for the month, not the claim: with more than one claim in a month, the first processed draws on it first, and later claims pay no more coinsurance than is left (S6, page 3). Breaking B shares it among the lines of one calendar month of service, in date order and then as entered. The date of service and the modifier set the month or months the coinsurance applies to (S8, 13014.5): a three-month line (JL) is for its month and the two after it, limited to $105 less what earlier lines drew in those months, and later lines in any of them find what it drew. CMS does not say how a three-month line's coinsurance splits across its months; Breaking B fills each month's $35 in turn, from the first. What other claims drew is not seen, so the limit's check on each insulin line is _partially checked_, needing claims history; in an uploaded file, earlier claims for the same patient and billing provider carry only code, date and units ([claims linked in a file](../bulk-and-edi.md#claims-linked-in-a-file)), so when one of them had insulin for a pump in a month the line is for, the line names it and says the patient may owe less and Medicare pay more, instead of guessing what it drew.

## Units and discarded drugs

One unit is the dosage in the code's descriptor. Units are whole multiples of it, rounded up (S2, 10 and 70), so Breaking B refuses a fraction of a unit, with a supplied rate too.

The amount discarded from a single-dose container is paid on a separate line with modifier JW, beside a line for the amount given with the same code. Modifier JZ attests that nothing was discarded. JW is not permitted when one billing unit already covers the dose and the discarded amount (S2, 40; S7, answers 1, 2, 11, 15 and 16).

- JW with JZ on one line says both that an amount was discarded and that none was, so Breaking B does not price it.
- From October 1, 2023, a claim that does not use the modifiers as CMS describes may be returned unprocessed (S7, answers 5 and 13), including one whose JW line has no line for the amount given with neither modifier, even beside a JZ line (S7, answer 16). Breaking B then does not price the JW line, and says why. A line refused for a fraction of a unit bills no amount given (S7, answer 15: "the number of units administered"), so it does not count. S7 says the line for the amount given has no modifier; Breaking B accepts one with other modifiers, such as a line both carry. Both amounts come from one container, so the line for the amount given must have the JW line's date of service; S7 does not say this in words. Before October 2023, the JW line is priced.
- Whether one billing unit already covered the dose and the discarded amount cannot be seen on a claim, so it is not checked.
- On a hospital outpatient or ambulatory surgical center (ASC) claim, the same two checks apply to the separately paid drugs S7 names, with OPPS status indicator G or K, or ASC payment indicator K2 (answer 21), against the lines of the same hospital's or ASC's claim, and those lines never pair with a drug billed outside them. Packaged drugs, status indicator N or payment indicator N1, need neither modifier (answer 23). JW and JZ change no rate there.

## What the file does not say

A code's presence or absence does not indicate coverage (S1, S2). A drug not in the file can still be paid at a limit the contractor sets (S1); Breaking B shows it as unpriced (PS-03), unless you supply a rate. Drugs are recognized by the code set's pricing indicator 51.

## Inputs, limits and validation

- **Inputs:** code, date of service, billed units, modifiers, charge.
- **Needs claim information (PS-05):** the deductible met on earlier claims.
- **History:** quarterly files, every quarter from January 2005 (S1).
- **Validation:** CMS's published limits, with the rounding in S2. No independent CMS calculator was found.

## Open questions

1. Whether the durable medical equipment contractors use other limits for drugs that are in the file: S2 (20.1) says these drugs are priced locally, and also that every contractor must accept the file. Breaking B uses the file.
2. A row with no payment limit, such as A9606 in October 2026: treated as priced by the contractor.
3. Blood products other than albumin, and the services of immune globulin at home (Q2052) have no estimate ([open item 99](../open-items.md#decisions)).

## Related

- [Ambulance fee schedule](ambulance.md)
- [DMEPOS fee schedule](dmepos.md)
- [Vaccine administration](vaccine-administration.md)
- [Spec 2, section 6.2: CPT content modes](../../specs/02-application/spec.md#62-cpt-content-modes-licensed)
