# Clinical laboratory fee schedule (PS-CLFS)

How Medicare Part B pays for clinical laboratory tests under the Clinical Laboratory Fee Schedule (CLFS), and how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) files. **Status: draft (Spec 2 A1).** Nothing here is implemented yet.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Payment](#payment)
- [Rates from 2027](#rates-from-2027)
- [Cost sharing](#cost-sharing)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-08.

| Ref | Source |
| --- | --- |
| S1 | [CLFS files](https://www.cms.gov/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files) |
| S2 | [Medicare Claims Processing Manual, chapter 16](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c16.pdf) |
| S3 | [CLFS overview](https://www.cms.gov/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs) |
| S4 | [Preliminary 2027 rates fact sheet](https://www.cms.gov/newsroom/fact-sheets/preliminary-calendar-year-cy-2027-medicare-clinical-laboratory-fee-schedule-payment-rates) |

## Release files

S1 lists quarterly files named by year and quarter (`26CLABQ1` to `26CLABQ4`); the fourth-quarter 2026 page reports 2,243 records. The files carry Current Procedural Terminology (CPT) content and have not been downloaded: they need accepted terms (CPT-09).

## Payment

- Since 2018, rates are generally the weighted median of private payer rates (S2, 20 and 20.3).
- The manual still states the lesser of the actual charge, the fee schedule amount and the national limitation amount for laboratories, physicians and hospital outpatients (S2, 30.3).
- Assignment is mandatory; an unassigned claim is processed as assigned (S2, 30.1).
- For hospitals under the outpatient prospective payment system, tests are generally packaged. They are paid separately when laboratory tests are the only outpatient services that day (S2, 30.3).
- Critical access hospitals are paid reasonable cost for their outpatients (S2, 30.3), so those services are not priced here.

## Rates from 2027

New private payer data sets the 2027 rates. From 2027 through 2029, the rate for a test may not fall by more than 15 percent a year; 2026 has no reduction (S3). CMS said it would post final 2027 rates in November 2026 (S4). The engine uses the published rates and never applies the limit itself.

## Cost sharing

Neither the deductible nor the coinsurance applies to tests paid on an assigned basis, specimen collection fees or the travel allowance. Laboratory codes paid under the physician fee schedule or at reasonable charge are generally subject to both (S2, 30.2).

## Inputs, limits and validation

- **Inputs:** code, date of service, units, setting, charge.
- **Needs claim information (PS-05):** for hospital outpatients, the other services that day.
- **History:** quarterly files on S1; how far back is not checked.
- **Validation:** CMS's published rates, once their terms are accepted.

## Open questions

1. Whether the final 2027 file is posted, and its layout.
2. Whether the national limitation amount still affects payment after 2017.
3. Specimen collection and travel allowance amounts.

## Related

- [Physician fee schedule](physician-fee-schedule.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
