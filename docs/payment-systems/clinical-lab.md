# Clinical laboratory fee schedule (PS-CLFS)

How Medicare Part B pays for clinical laboratory tests under the Clinical Laboratory Fee Schedule (CLFS), how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) files, and how it prices from them. **Status: implemented in Spec 2 C2**, as [How Breaking B prices it](#how-breaking-b-prices-it) describes; what each rule covers is in [rule coverage](../reference/rule-coverage.md#clinical-laboratory-tests).

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Payment](#payment)
- [Rates from 2027](#rates-from-2027)
- [Cost sharing](#cost-sharing)
- [How Breaking B prices it](#how-breaking-b-prices-it)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-08; S1 and S2 again on 2026-12-12 (S2 at revision 13746).

| Ref | Source |
| --- | --- |
| S1 | [CLFS files](https://www.cms.gov/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files) |
| S2 | [Medicare Claims Processing Manual, chapter 16](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c16.pdf) |
| S3 | [CLFS overview](https://www.cms.gov/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs) |
| S4 | [Preliminary 2027 rates fact sheet](https://www.cms.gov/newsroom/fact-sheets/preliminary-calendar-year-cy-2027-medicare-clinical-laboratory-fee-schedule-payment-rates) |

## Release files

S1 lists one page per quarter, named by year and quarter (`26CLABQ1` to `26CLABQ4`); each links its ZIP file through a CMS license page. The file holds the same table as comma-separated values, text, a spreadsheet and a Portable Document Format (PDF) file. Breaking B reads the comma-separated copy, whose column names follow a few title rows ([source definition](../../data/sources/clinical-lab.yaml)); the text copy's title rows differ from quarter to quarter.

Each row has a code, a modifier (blank, or QW for a test waived under the Clinical Laboratory Improvement Amendments), its own effective date, an indicator and a rate. Indicator N is a national rate; L means the contractor prices the test, with a rate of zero. The fourth-quarter 2026 file has 2,243 rows, 48 of them Healthcare Common Procedure Coding System (HCPCS) Level II; the rest are Current Procedural Terminology (CPT) content, kept only with an accepted license (CPT-09). Breaking B reads releases from 2026, the first year whose layout was checked.

## Payment

- Through 2017, payment was the lesser of the charge, a local fee schedule amount and a national limitation amount (NLA). Since 2018, the rate for a code is generally the weighted median of private payer rates, the one rate the file carries (S2, 20 and 20.3); section 30.3 of S2 still names the NLA.
- Assignment is mandatory; an unassigned claim is processed as assigned (S2, 30.1).
- For hospitals under the outpatient prospective payment system, tests are generally packaged. They are paid separately when laboratory tests are the only outpatient services that day (S2, 30.3). Section 30.3 still names 62 percent amounts for a sole community hospital, from the fee schedules before 2018 (S2, 20.1 and 20.3).
- Critical access hospitals are paid reasonable cost for their outpatients, and hospitals in a state with a waiver, such as Maryland, are paid outside the fee schedule, with cost sharing (S2, 30.3).
- From 2019, when every test of a panel that has its own code is performed, the panel code is billed, not its tests; a claim billing the tests instead is returned (S2, 90.2). Since 2018, panels without their own code are not recognized (S2, 90.3).

## Rates from 2027

New private payer data sets the 2027 rates. 2026 has no reduction, and from 2027 through 2029 the rate for a test may not fall by more than 15 percent a year (S3). [H.R. 1520](https://www.govinfo.gov/content/pkg/BILLS-119hr1520enr/html/BILLS-119hr1520enr.htm) (Sec. 303), enrolled in December 2026, extends the period with no reduction through March 31, 2027 and starts the reductions on April 1, 2027. CMS said it would post final 2027 rates in November 2026 (S4); on 2026-12-17 the files page listed none. The engine uses the published rates and never applies the limit itself. A revised quarter, such as `25CLABQ3V2`, replaces the quarter's release ([decision 0048](../adr/0048-releases-that-replace-a-quarter.md)).

## Cost sharing

Neither the deductible nor the coinsurance applies to tests paid on an assigned basis, specimen collection fees or the travel allowance. Laboratory codes paid under the physician fee schedule or at reasonable charge are generally subject to both (S2, 30.2).

## How Breaking B prices it

- **Which codes.** Those the quarter's file lists on the date of service, and those whose first HCPCS pricing indicator is the laboratory fee schedule's, 21. A line whose modifier picks a laboratory physician's interpretation in the relative value file (PC/TC indicator 6) is the [physician fee schedule](physician-fee-schedule.md#policy-indicators)'s instead. So with no release loaded, such a code says the data is missing or held. The code set's later pricing indicators are not read, so a code with 21 only there, such as P9612, says so only once a release is loaded.
- **Amount.** `rate x units`, rounded to the cent. The rate needs no location: the file's rates are national.
- **QW.** With QW on the line, the file's QW row, which carries the same rate as the code's own row in the files read; where the file lists none, the code's own row. Whether the laboratory may perform the test as waived is not checked.
- **No estimate,** each with its reason: indicator L (the contractor prices it); a code with pricing indicator 21 that the quarter's file has no rate for (no rate listed); a date before the row's effective date (not yet effective). That date is a day on which a date range comparison and the available dates look again ([Other dates](../pricing-explanations.md#other-dates)).
- **Assignment.** Mandatory, so the estimate does not label it as an assumption, and an entered participation changes nothing (S2, 30.1).
- **After the amount:** the lesser of the charge and the rate (S2, 30.3), and sequestration.
- **Cost sharing.** None: no deductible is drawn and the coinsurance is 0 percent (S2, 30.2), from an effective-dated policy parameter.
- **Specimen collection.** Collection fees are in the file and priced like tests. For the Level II collection codes (S2, 60.1.2), whether the patient, specimen and encounter qualify is reported as needing claim information (S2, 60.1).
- **Not implemented,** each reported on the estimate: how a hospital's outpatient test is paid (S2, 30.3), which needs claim information; payment rules of modifiers other than QW; and, on a Level I test, the panel rules (S2, 90.2, 90.3). From 2019, a claim billing every part of a chemistry panel with a code of its own on separate lines is returned; before, a panel was paid at the lesser of its rate and its parts'. The panels and their parts are Level I codes, and each line is priced alone.
- **Not implemented or reported:** the travel allowance (S2, 60.2), a flat rate for 20 eligible miles or less, or a rate per mile from the Internal Revenue Service (IRS) standard mileage rate and the median hourly wage of phlebotomists, each prorated across patients. The file does not list its codes, whose HCPCS pricing indicator is the contractor's, so the estimate says the contractor sets the price.

## Inputs, limits and validation

- **Inputs:** code, modifier, date of service, units, charge.
- **Needs claim information (PS-05):** for hospital outpatients, the kind of hospital and the other services that day; for a collection fee, the patient, specimen and encounter.
- **History:** quarterly files from 2026; earlier layouts were not checked.
- **Validation:** in the licensed tier, every row of the four 2026 quarters, loaded from the comma-separated copy, prices as the text copy of the same file lists it ([licensed tier](../development.md#licensed-tier)). This checks reading, not an independent calculation; no other source of the same amounts was found.

## Open questions

1. The final 2027 file: not posted on S1 when read on 2026-12-12.

## Related

- [Physician fee schedule](physician-fee-schedule.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
