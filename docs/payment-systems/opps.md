# Hospital outpatient prospective payment system (PS-OPPS)

How Medicare Part B pays hospitals under the Outpatient Prospective Payment System (OPPS), and how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) files. **Status: draft (Spec 2 A1).** Nothing here is implemented yet.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Payment](#payment)
- [Packaging](#packaging)
- [Discounts and adjustments](#discounts-and-adjustments)
- [Copayment](#copayment)
- [Changes in 2027](#changes-in-2027)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-08.

| Ref | Source |
| --- | --- |
| S1 | [OPPS quarterly addenda](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates) |
| S2 | [Medicare Claims Processing Manual, chapter 4](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c04.pdf) |
| S3 | [2027 OPPS and ASC final rule fact sheet](https://www.cms.gov/newsroom/fact-sheets/calendar-year-2027-hospital-outpatient-prospective-payment-system-opps-ambulatory-surgical-center-0) |

## Release files

S1 lists Addendum A (payment groups), Addendum B (codes) and Addendum Q for each quarter, with correction dates in the release name. January 2027 is not listed yet. Addendum B carries Current Procedural Terminology (CPT) content and has not been downloaded: it needs accepted terms (CPT-09). The terms of A and Q are unverified.

## Payment

Each separately paid code belongs to an Ambulatory Payment Classification (APC), which sets one rate and one copayment (S2, 10.2).

1. National rate: the APC's relative weight times the conversion factor, as published (S2, 10.3).
2. Wage adjustment: `rate x (0.6 x wage index + 0.4)`, using the hospital's inpatient wage index after reclassification and floors (S2, 10.8).
3. Other adjustments, then the copayment.

## Packaging

The status indicator decides (S2, 10.4 and 10.4.1):

| Status | Payment |
| --- | --- |
| S, T, V | Separate. That T marks the procedures discounted below is not yet verified |
| N | Never separate |
| Q1 | Separate only if the claim has no S, T or V service |
| Q2 | Separate only if the claim has no T service |
| Q3 | May be part of a composite APC |
| Q4 | Laboratory test: packaged with J1, J2, S, T, V, Q1, Q2 or Q3; otherwise paid under the laboratory fee schedule |
| J1 | Comprehensive: one payment covers the other services on the claim |
| J2 | Comprehensive for specific combinations |

When several Q1 or Q2 services qualify, only the highest paid is separate.

## Discounts and adjustments

- Several surgical procedures in one session: 100 percent for the highest weight, 50 percent for the others; coinsurance falls in proportion (S2, 10.5).
- Procedures discontinued after the patient is prepared and taken to the procedure room, but before any planned anesthesia, or when none is planned: 50 percent (S2, 10.5).
- Rural sole community hospitals: 7.1 percent more for most services, not separately paid drugs (S2, 10.6.1).
- Hospitals that miss quality reporting: payment and copayment are multiplied by a published factor (S2, 10.6.2.4).
- Outliers need the hospital's charges and are flagged, not calculated (PS-06).

## Copayment

From S2, 30.2, with the program percentage as `(national rate - national copayment) / national rate`:

1. Subtract any unmet deductible from the adjusted rate.
2. Medicare's preliminary share is the remainder times the lower of the program percentage and 80 percent.
3. The rest is the copayment, capped at that year's inpatient hospital deductible; Medicare pays anything above the cap.

The cap is $1,776 in 2027 ([MM14683](https://www.cms.gov/files/document/mm14683-medicare-deductible-coinsurance-premium-rates-cy-2027-update.pdf)). Hospitals may elect a lower copayment (S2, 30.1). CMS's example: a $300 adjusted rate, 70 percent and a $100 unmet deductible give $140 from Medicare and $160 from the patient.

## Changes in 2027

From S3:

- Drugs bought under the 340B program are paid at average sales price minus 28 percent.
- Imaging without contrast at excepted off-campus departments is paid at a rate equivalent to the physician fee schedule, except at rural sole community hospitals. Clinic visits and drug administration already were.
- In Alaska and Hawaii, the non-labor share gets a cost-of-living adjustment.
- The conversion factor for non-drug services is cut by 2 percent instead of 0.5 percent, except for hospitals that enrolled after January 1, 2018.

So a 2027 estimate needs the hospital's enrollment timing, whether it bought a drug under 340B, and whether the department is off campus. An input nobody supplies is reported as missing (ENG-07).

## Inputs, limits and validation

- **Inputs:** hospital, date of service, every code on the claim, modifiers, units, and the 2027 inputs above.
- **Needs claim information (PS-05):** charges for outliers, and a hospital's elected copayment.
- **History:** quarterly addenda on S1; how far back is not checked.
- **Validation:** published rates before wage adjustment. CMS's pricer programs are not yet evaluated (PS-07).

## Open questions

1. Which modifiers identify 340B drugs and off-campus departments in 2027, and how the published rates reflect each cut.
2. The outpatient Provider Specific File. CMS's [text-format page](https://www.cms.gov/medicare/payment/prospective-payment-systems/provider-specific-data-public-use-text-format) names it, last seen for October 2025. The newer [Parquet page](https://www.cms.gov/medicare/payment/prospective-payment-systems/provider-specific-data-public-use-parquet-format) lists files through July 2026 without naming outpatient, and points to the Provider Data Service for the most current data, which was not opened.
3. Wage index tables, the remaining status indicators, and composite and comprehensive APC criteria.
4. The 2026 inpatient deductible; rounding.

## Related

- [Ambulatory surgical center payment system](asc.md)
- [Clinical laboratory fee schedule](clinical-lab.md)
- [Part B drugs](part-b-drugs.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
