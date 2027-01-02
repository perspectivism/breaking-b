# Vaccine administration (PS-VAX)

How Medicare Part B pays for giving an influenza, pneumococcal, hepatitis B or COVID-19 vaccine, and for giving one at home; how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) files, and how it prices from them. The vaccine itself is a [Part B drug](part-b-drugs.md#influenza-and-covid-19-vaccines). What each rule covers is in [rule coverage](../reference/rule-coverage.md#vaccine-administration).

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Payment](#payment)
- [The home payment](#the-home-payment)
- [Who is paid another way](#who-is-paid-another-way)
- [Cost sharing](#cost-sharing)
- [How Breaking B prices it](#how-breaking-b-prices-it)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Read on 2026-12-18.

| Ref | Source |
| --- | --- |
| S1 | [CMS vaccine pricing page](https://www.cms.gov/medicare/payment/part-b-drugs/vaccine-pricing), and its 2026 and 2027 locality files |
| S2 | [Medicare Claims Processing Manual, chapter 18](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c18.pdf), section 10 |
| S3 | [Medicare Benefit Policy Manual, chapter 15](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/bp102c15.pdf), 50.4.4, part 2 |
| S4 | [42 CFR 410.152](https://www.ecfr.gov/current/title-42/section-410.152), paragraphs (h) and (l), and [410.160](https://www.ecfr.gov/current/title-42/section-410.160), paragraph (b) |

CFR is the Code of Federal Regulations.

## Release files

S1 lists two ZIP files for each year. Both give a row for each of the physician fee schedule's 109 localities, with its geographic adjustment factor (GAF) and an amount for each code in a column named after the code.

| File | Codes | Dataset |
| --- | --- | --- |
| Influenza, pneumococcal and hepatitis B | Healthcare Common Procedure Coding System (HCPCS) Level II G0008, G0009 and G0010, and M0201 for the home payment | [`vaccine-administration`](../../data/sources/vaccine-administration.yaml) |
| COVID-19 | One Level I (CPT) code, and M0201 again | [`covid-vaccine-administration`](../../data/sources/covid-vaccine-administration.yaml), only with an [accepted license](../data-licensing.md) |

Breaking B reads the accessible ("Section 508") copy: comma-separated, except for COVID-19 in 2026, a workbook. The first row has the national amounts and belongs to no locality; it is left out. Releases are read from 2026: 2025's influenza file also holds the COVID-19 code.

Before a release is published, every rate of a code must fit one national amount times the locality's GAF, rounded to the cent. All 109 rows of each file read do.

## Payment

- **Amount.** $30 a dose from 2022, and $40 for COVID-19, raised each year by the Medicare Economic Index and adjusted by the locality's GAF (S4, (h)). 2027's national amounts are $35.52 and $47.36 (S1).
- **COVID-19.** Falls to the other vaccines' amount the year after the emergency use declaration of March 27, 2020 ends (S4, (h)(2)(ii)). CMS's file for the year carries whichever applies.
- **Each dose** is paid (S3, 50.4.4, part 2.E).
- **Assignment** is not mandatory for giving a vaccine, though it is for the vaccine and for roster billers; a provider who does not accept it may collect its charge from the patient, and no limiting charge applies (S2, 10.2.5.2).
- **No shortage area bonus** (S2, 10.2.5.2).
- **2027.** The factors include the 1.0 floor on the work index, which the file says runs through April 1, 2027. If it ends, CMS could change later 2027 amounts.

## The home payment

M0201 is paid beside the dose, for COVID-19 vaccines since June 8, 2021 ([CMS's vaccine prices](https://www.cms.gov/medicare/payment/part-b-drugs/vaccine-pricing), retrieved 2027-01-02) and for any of these vaccines since 2024 (S4). It is $42.04 nationally in 2027 (S1). It is paid once for a patient for each home visit, however many vaccines are given (S3). The patient must have difficulty leaving home or getting the vaccine elsewhere, the visit must be only for vaccines, and the home must not be an institution (S4, (h)(3)(iii)). It is not paid when another Medicare service is furnished at the same home that day (S3).

## Who is paid another way

S2 (10.2.2.1) sets the method by who bills:

| Biller | Method |
| --- | --- |
| Physicians and suppliers; skilled nursing facilities; hospices; independent dialysis facilities; comprehensive outpatient rehabilitation facilities; Indian Health Service hospitals; the professional services of a [critical access hospital](critical-access.md) under Method II | The locality rates here |
| Hospitals under the outpatient prospective payment system (OPPS), and home health agencies | The OPPS rate |
| Other hospitals, critical access hospitals and hospital-based dialysis facilities | Reasonable cost |
| Rural health clinics and federally qualified health centers | A national fee schedule from July 1, 2025, settled on the cost report |

## Cost sharing

None: Medicare pays 100 percent (S4, 410.152(l)(1)), and the deductible does not apply (410.160(b); S2, 10).

## How Breaking B prices it

- **Which codes.** G0008, G0009, G0010 and M0201, and the code of the COVID-19 file once it is loaded. Without the file, that code's estimate says no supported system pays it.
- **Amount.** `locality rate x units`. The locality comes from the ZIP code where the vaccine was given; without one there is no estimate. The trace shows the GAF beside CMS's rate and does not recompute the rate.
- **After the amount:** the lesser of the charge and the rate, then sequestration. No source read states the lesser-of rule for these services; it is applied as for other Part B services.
- **Units.** Part of a dose is refused. So is M0201 with more than one unit, or on a second line of the day.
- **The home payment's conditions** are listed under **What this estimate assumes**, since a claim line does not show them. Without a line for giving a vaccine that day, the estimate asks for it under **Attention**; with another service that day, it names its line. The code says the vaccine was given at home, so the place of service changes nothing.
- **Hospitals.** With a hospital's outpatient department as the setting, the [OPPS estimate](opps.md) is the only one. Other facilities cannot be told from a line, so every estimate says, under **What this estimate assumes**, that a practice, pharmacy or other supplier bills it.
- **Modifiers** are reported, not evaluated.

## Inputs, limits and validation

- **Inputs:** code, ZIP code, date of service, units, charge.
- **Needs claim information (PS-05):** who bills, and the home visit.
- **History:** from 2026.
- **Not priced here:** giving any other vaccine.
- **Validation:** the rates are CMS's own published amounts, so there is no independent figure to compare. The load check above and the [licensed tier](../development.md#licensed-tier) test that each file is read whole.

## Open questions

1. How several patients vaccinated in one home are paid: S3 refers to chapter 18, section 10.1.5, and the chapter read has no such section. Enter one patient's services, as for every estimate.

## Related

- [Decision 0055: vaccine administration](../adr/0055-vaccine-administration.md)
- [Part B drugs](part-b-drugs.md)
- [Physician fee schedule](physician-fee-schedule.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
