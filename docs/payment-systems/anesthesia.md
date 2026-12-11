# Anesthesia (PS-ANE)

How Medicare Part B pays for anesthesia services, and how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) files. **Status: draft (Spec 2 A1).** Nothing here is implemented yet.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Formula](#formula)
- [Who performs the service](#who-performs-the-service)
- [Cost sharing](#cost-sharing)
- [Formula check](#formula-check)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-08.

| Ref | Source |
| --- | --- |
| S1 | [Anesthesiologists Information Center](https://www.cms.gov/medicare/payment/fee-schedules/physician/anesthesiologists-center) |
| S2 | [Medicare Claims Processing Manual, chapter 12](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c12.pdf) |

## Release files

S1 links one conversion factor file per year. The 2026 and 2027 files have 109 rows, one per contractor and locality, with the three Geographic Practice Cost Indices (GPCIs) and two conversion factors: one for Qualifying Alternative Payment Model (APM) Participants (QPs) and one for everyone else. They contain no procedure codes. Breaking B loads them from 2026, the first year with two factors, reading the comma-separated copy of the first sheet ([source definition](../../data/sources/anesthesia.yaml)). The column headings state the year and the national factors, and change each year, so they are matched by pattern; the GPCI columns are not read.

Base units are in a separate file, keyed by Current Procedural Terminology (CPT) code and last posted for 2022; S1 says they are unchanged through 2027. Breaking B reads its tab-separated copy, whose column names take three rows ([source definition](../../data/sources/anesthesia-base-units.yaml)). The release prices from the year in its link until a later one, since CMS posts the file again only when it changes. Every row is CPT content, so without an accepted license nothing is loaded and the release is held, until an Admin who holds a license uploads the file (CPT-09).

## Formula

`(base units + time units) x locality conversion factor` (S2, 50.A)

- Time units are the reported minutes divided by 15, rounded to one decimal place (S2, 50.G).
- With several procedures, only the highest base unit value counts, with the time for all of them (S2, 50.E).

## Who performs the service

| Modifier | Situation | Payment (S2, 50 and 140) |
| --- | --- | --- |
| AA | Anesthesiologist, personally performed | Full |
| QZ | Certified registered nurse anesthetist without medical direction | Not more than the full amount |
| QK | Physician directing two to four concurrent procedures | 50 percent |
| QY | Physician directing one nonphysician anesthetist | 50 percent |
| QX | Nonphysician anesthetist under medical direction | 50 percent |
| AD | Physician supervising more than four concurrent procedures | Three base units, plus one time unit if the physician documents presence at induction |

QS (monitored anesthesia care) is informational and needs one of these modifiers too. An anesthesia line without a payment modifier is missing an input (ENG-07).

## Cost sharing

For nonphysician anesthetists, the usual Part B deductible and coinsurance apply and assignment is mandatory (S2, 140.3).

## Formula check

Each file's second sheet gives the work, practice expense and malpractice shares: 0.787, 0.147 and 0.066 in 2026; 0.784, 0.152 and 0.064 in 2027. The national factor times the sum of share times GPCI, rounded to the cent, reproduces both published factors on all 109 rows in both years. **Proposed for the engine:** use the published locality factors; keep this calculation as a validation check on each new file.

No 2026 row has a work GPCI below 1.0; 49 rows in 2027 do. A later change in law could make CMS republish the 2027 file.

## Inputs, limits and validation

- **Inputs:** base units (from the code), minutes, date of service, locality or ZIP code, payment modifier, QP status, charge.
- **Needs claim information (PS-05):** concurrent procedures, when no modifier states them.
- **History:** one conversion factor file per year; only 2026 and 2027 were opened.
- **Validation:** the formula check above covers the factors only. No published amounts per service were found.

## Open questions

1. How to round the final amount; S2 does not say.
2. Deductible, coinsurance and lesser-of rules for anesthesiologists.
3. The exact QZ amount, which S2 states only as a ceiling.
4. Teaching anesthesiologist rules (S2, 100.1.4 and 140.5).

## Related

- [Physician fee schedule](physician-fee-schedule.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
