# Anesthesia (PS-ANE)

How Medicare Part B pays for anesthesia services, how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) files, and how it prices from them. **Status: implemented in Spec 2 C1**, as [How Breaking B prices it](#how-breaking-b-prices-it) describes; what each rule covers is in [rule coverage](../reference/rule-coverage.md#anesthesia). Every anesthesia code is Current Procedural Terminology (CPT) content, so it prices only with licensed base units.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Formula](#formula)
- [Who performs the service](#who-performs-the-service)
- [Cost sharing](#cost-sharing)
- [Formula check](#formula-check)
- [How Breaking B prices it](#how-breaking-b-prices-it)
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

S1 links one conversion factor file per year. The 2026 and 2027 files have 109 rows, one per contractor and locality, with the three Geographic Practice Cost Indices (GPCIs) and two conversion factors: one for Qualifying Alternative Payment Model (APM) Participants (QPs) and one for everyone else. They contain no procedure codes. Breaking B loads them from 2026, the first year with two factors, reading the comma-separated copy of the first sheet ([source definition](../../data/sources/anesthesia.yaml)). The column headings state the year and the national factors, and change each year, so they are matched by pattern, as are the GPCI columns.

CMS replaced the 2027 file on 2026-12-16 with factors that apply H.R. 1520, which raises payment and keeps the 1.0 floor of the work GPCI only through March 31, 2027 ([physician fee schedule](physician-fee-schedule.md#conversion-factors)). The file does not say that it ends, so the source definition does: its factors, 20.5811 and 20.6853 nationally, price January to March. The definition names that one file; any other for 2027, such as one for April on, is held until an Admin approves a definition that gives its dates ([open items](../open-items.md), 92).

From 2027, CMS also posts the second sheet, the shares, as its own comma-separated file, which Breaking B reads where present; the 2026 shares are only in the workbook.

Base units are in a separate file, keyed by CPT code and last posted for 2022; S1 says they are unchanged through 2027. Breaking B reads its tab-separated copy, whose column names take three rows ([source definition](../../data/sources/anesthesia-base-units.yaml)). The release prices from the year in its link until a later one, since CMS posts the file again only when it changes. Every row is CPT content, so without an accepted license nothing is loaded and the release is held, until an Admin who holds a license uploads the file (CPT-09).

## Formula

`(base units + time units) x locality conversion factor` (S2, 50.A)

- Time units are the reported minutes divided by 15, rounded to one decimal place (S2, 50.G). One code has none: it is paid in base units alone (S2, 50.G).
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

Anesthesia for a colorectal cancer screening has neither. When the screening becomes diagnostic (modifier PT), the one anesthesia code CMS lists has no deductible and the year's lower coinsurance, 15 percent through 2026 and 10 percent from 2027 through 2029 ([preventive services](physician-fee-schedule.md#preventive-services)).

## Formula check

Each file's second sheet gives the work, practice expense and malpractice shares: 0.787, 0.147 and 0.066 in 2026; 0.784, 0.152 and 0.064 in 2027. The national factor times the sum of share times GPCI, rounded to the cent, reproduces both published factors on all 109 rows in both years. Neither S2 nor 42 Code of Federal Regulations (CFR) 414.46 (2024 edition, read 2026-12-18) states how the factor is adjusted for a locality, so this is what the files show rather than a stated rule. Breaking B prices from the published locality factors, and the step that takes one says so in words ([Step-by-step math](../pricing-explanations.md#step-by-step-math)). Before using a release, it checks two things, and a release that fails either waits for an Admin ([Checks](../data-pipeline.md#checks)):

- **Columns.** Each column's name states its national factor, such as 20.5811 and 20.6853 in 2027. One locality adjustment must give both of a row's factors from those two, within rounding, which swapped columns do not: all 109 rows pass in 2026 and 2027, and none would with the columns swapped.
- **Formula.** Every row must fit one national factor under that release's shares, the one its column's name states. A release without its own shares sheet, such as 2026's, whose shares are only in the workbook, is not recomputed, since each year's shares differ, and the check's result says so.

No row of the 2026 file, or of the 2027 file for January to March, has a work GPCI below 1.0.

## How Breaking B prices it

- **Which codes.** Those in the base unit file, or with physician fee schedule (PFS) status J.
- **Amount.** `(base units + time units) x the locality's conversion factor`, rounded to the cent once; S2 does not state the rounding. The units of a line are its minutes; the time units are minutes divided by 15, rounded to one decimal, which the trace shows as its own step.
- **The code without time units.** Breaking B reads it from S2 (50.G) while CPT content is enabled, and an Admin confirms it ([decision 0021](../adr/0021-payment-modifiers.md)); it is then priced in base units alone, whatever the minutes, and labeled. Until then every code's minutes count, and the check says that the amount is too high if this is that code.
- **In an 837P file.** A line is priced only when it says it counts minutes ([bulk jobs](../bulk-and-edi.md#837p-files)).
- **Location.** A ZIP code is required: the factors are by locality, and CMS publishes no national one in these files.
- **QP status.** From 2026, when unknown, both estimates, as for the [physician fee schedule](physician-fee-schedule.md#how-breaking-b-prices-it).
- **Modifiers.** One payment modifier is required. AA and QZ pay the full amount; QK, QY and QX 50 percent; AD three base units without time units, labeled that the contractor may allow one more for presence at induction. QS, G8, G9 and GC change nothing; AQ claims the shortage area bonus; PT marks a screening that became diagnostic. Of the CPT modifiers, only those an Admin confirmed as changing no amount ([decision 0021](../adr/0021-payment-modifiers.md); S2, 20.5) and the one for a distinct service, which answers a [code pair edit](coding-edits.md), are taken; any other leaves the line unpriced with the reason.
- **Not implemented,** each unpriced with its reason or labeled: payment to a nonparticipating provider, and several procedures in one case, which are billed as one line (S2, 50.E), so each line is priced as entered. A published medically unlikely edit (MUE) limits units of service, so it is not compared with minutes, and the amounts are marked as before that edit.
- **Not used.** The practitioner type: the payment modifier says who furnished the service. A supplied rate: it is per unit, and an anesthesia line's units are minutes.
- **Beside its operation.** Both are paid: the payment modifier says that someone other than the surgeon gave the anesthesia, so the [code pair edits](coding-edits.md#how-breaking-b-applies-them) between them do not deny it.
- **In a critical access hospital** that bills for its clinicians, Medicare's share is multiplied by 115 percent, and the units on its claim are minutes ([critical access hospitals](critical-access.md)).
- **After the amount:** the lesser of the charge, the deductible and coinsurance, an entered Merit-based Incentive Payment System (MIPS) adjustment and sequestration, as for the physician fee schedule. Which anesthesia has no cost sharing is known once an Admin confirms CMS's lists of preventive services ([decision 0052](../adr/0052-preventive-services.md)); until then, what Medicare and the patient pay is unknown.
- **Shortage area bonus.** A physician's anesthesia (AA, AD, QK or QY) in a primary care Health Professional Shortage Area (HPSA) earns the [physician fee schedule's bonus](physician-fee-schedule.md#how-breaking-b-prices-it), shown apart from the totals (S2, 90.4.5.B). QX and QZ, an anesthetist's, earn none.

## Inputs, limits and validation

- **Inputs:** base units (from the code), minutes, date of service, ZIP code, payment modifier, QP status, charge, MIPS adjustment.
- **Needs claim information (PS-05):** concurrent procedures, when no modifier states them.
- **History:** one conversion factor file per year; only 2026 and 2027 were opened.
- **Validation:** the [checks above](#formula-check) cover the factors only. The manual's worked examples for [critical access hospitals](critical-access.md#inputs-limits-and-validation) match; no other published amounts per service were found.

## Open questions

1. How to round the final amount; S2 does not say. Breaking B rounds once, to the cent, and then rounds the medically directed 50 percent again, as the physician fee schedule rounds each adjusted amount (chapter 12, 40.6.C.17). No published amount per service was found to check either against.
2. The exact QZ amount, which S2 states only as a ceiling; Breaking B uses the full amount.
3. Teaching anesthesiologist rules (S2, 100.1.4 and 140.5).

## Related

- [Physician fee schedule](physician-fee-schedule.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
