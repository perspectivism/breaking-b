# Physician fee schedule (PS-PFS)

How Medicare Part B pays under the Physician Fee Schedule (PFS), how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) files, and how it prices from them. **Status: implemented in Spec 2 C1**, as [How Breaking B prices it](#how-breaking-b-prices-it) describes; what each rule covers is in [rule coverage](../reference/rule-coverage.md#physician-fee-schedule).

Current Procedural Terminology (CPT) modifiers are described in words and never listed. Breaking B reads them [from CMS's manual](../adr/0021-payment-modifiers.md) while CPT content is enabled, and prices with the ones an Admin confirmed.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Formula](#formula)
- [Conversion factors](#conversion-factors)
- [Facility and non-facility rates](#facility-and-non-facility-rates)
- [Policy indicators](#policy-indicators)
- [Multiple and bilateral procedures](#multiple-and-bilateral-procedures)
- [Surgical assistants and co-surgeons](#surgical-assistants-and-co-surgeons)
- [Global surgery and split care](#global-surgery-and-split-care)
- [New rules in 2027](#new-rules-in-2027)
- [Practitioner type](#practitioner-type)
- [Participation and the limiting charge](#participation-and-the-limiting-charge)
- [Preventive services](#preventive-services)
- [Shortage area bonus](#shortage-area-bonus)
- [How Breaking B prices it](#how-breaking-b-prices-it)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-08.

| Ref | Source |
| --- | --- |
| S1 | [PFS relative value files](https://www.cms.gov/medicare/payment/fee-schedules/physician/pfs-relative-value-files) |
| S2 | [Medicare Claims Processing Manual, chapter 12](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c12.pdf) |
| S3 | [Medicare Claims Processing Manual, chapter 23](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c23.pdf), addendum: fee schedule database layout |
| S4 | [Medicare Claims Processing Manual, chapter 1](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c01.pdf) |
| S5 | [2027 PFS final rule](https://www.federalregister.gov/documents/2026/11/09/2026-22743/medicare-and-medicaid-programs-cy-2027-payment-policies-under-the-physician-fee-schedule-and-other) |
| S6 | [2027 PFS final rule fact sheet](https://www.cms.gov/newsroom/fact-sheets/calendar-year-cy-2027-medicare-physician-fee-schedule-final-rule) |
| S7 | [Physician bonuses in shortage areas](https://www.cms.gov/medicare/payment/physician-bonuses-health-professional-shortage-areas-hpsas) |
| S8 | [Medicare Claims Processing Manual, chapter 5](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c05.pdf): therapy |
| S9 | [Change request 7442](https://www.cms.gov/regulations-and-guidance/guidance/transmittals/downloads/r995otn.pdf) (2011) and [change request 7747](https://www.cms.gov/regulations-and-guidance/guidance/transmittals/downloads/r1104otn.pdf) (2012; retrieved 2026-12-26): imaging reduction |
| S10 | [Change request 7848](https://www.cms.gov/regulations-and-guidance/guidance/transmittals/downloads/r1149otn.pdf) (2012): cardiovascular and ophthalmology reductions |
| S11 | [Change request 7050](https://www.cms.gov/regulations-and-guidance/guidance/transmittals/downloads/r826otn.pdf) (2010): therapy reduction |
| S12 | [Title 42 of the Code of Federal Regulations (CFR), section 414.62](https://www.ecfr.gov/current/title-42/section-414.62): clinical psychologists (retrieved 2026-12-11) |
| S13 | [PFS national payment amount file](https://www.cms.gov/medicare/payment/fee-schedules/physician/national-payment-amount-file) |
| S14 | [Mandatory Payment Reductions in the Medicare Fee-for-Service Program, "Sequestration"](https://www.cms.gov/outreach-and-education/outreach/ffsprovpartprog/downloads/2013-03-08-standalone.pdf) (CMS, March 8, 2013; retrieved 2026-12-11) |
| S15 | [Transmittal R14071OTN](https://www.cms.gov/files/document/r14071otn.pdf), change request 14517 (2026-12-07; retrieved 2026-12-16): the same-day visit reduction |
| S16 | 42 CFR [410.152(l)](https://www.ecfr.gov/current/title-42/section-410.152) and [410.160(b)](https://www.ecfr.gov/current/title-42/section-410.160) (retrieved 2026-12-18): preventive services |
| S17 | [Medicare Preventive Services](https://www.cms.gov/medicare/prevention/prevntiongeninfo/medicare-preventive-services/mps-quickreferencechart-1.html) (MLN006559; retrieved 2026-12-18) and [Transmittal R13910OTN](https://www.cms.gov/files/document/r13910otn.pdf), change request 14464 (2026-08-14; retrieved 2026-12-18) |
| S18 | [Medicare Claims Processing Manual, chapter 18](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c18.pdf), sections 60.1.1 (retrieved 2026-12-18) and 20.3 (retrieved 2026-12-26) |
| S19 | [Transmittal R11772OTN](https://www.cms.gov/files/document/r11772otn.pdf) (2022-12-29; retrieved 2026-12-19): coinsurance of procedures beyond a planned colorectal screening |
| S20 | [Medicare Claims Processing Manual, chapter 13](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c13.pdf) (retrieved 2026-12-19 and 2026-12-29): the technical component for hospital patients, and older imaging equipment |
| S21 | [H.R. 1520](https://www.govinfo.gov/content/pkg/BILLS-119hr1520enr/html/BILLS-119hr1520enr.htm), as enrolled (retrieved 2026-12-17): payment from January 1 to March 31, 2027 |
| S22 | [Transmittal R13753CP](https://www.cms.gov/files/document/r13753cp.pdf), change request 14447 (2026-05-07; retrieved 2026-12-26): visit complexity |
| S23 | [Modifier B1 and B2 adjusted relative values](https://www.cms.gov/medicare/payment/fee-schedules/physician/federal-regulation-notices/cms-1848-f), published with S5 (updated 2026-12-08; retrieved 2026-12-26) |

## Release files

S1 lists releases by year and letter: `RVU26A` to `RVU26D` for 2026, and `RVU27A`. The letter is the quarter the release takes effect: A January, B April, C July, D October. An R after it, as in `RVU24AR`, replaces the quarter's release from the day its page states ("rates effective March 9, 2024"), and the release it replaces keeps the days before; a number after the R, as in `RVU18AR1`, is a later replacement ([decision 0048](../adr/0048-releases-that-replace-a-quarter.md)). File names carry an update date, so a corrected file can have a new name. Releases from 2026 are loaded, the first year with a conversion factor for Qualifying Alternative Payment Model (APM) Participants (QPs).

Each release is a ZIP archive with the relative value file in three formats, the Geographic Practice Cost Index (GPCI) file, the localities, the anesthesia factors, the amounts for the cap at the Outpatient Prospective Payment System (OPPS) rate and the record layout (`RVU26D.pdf`, `RVU27A.pdf`). Breaking B reads, as described in its [source definition](../../data/sources/physician-fee-schedule.yaml):

| File | Read | 2026 | From 2027 |
| --- | --- | --- | --- |
| Relative values, fixed-width text | Each code and modifier: status, the three relative value units (RVUs) and both "not applicable" (NA) indicators, the policy indicators, the shares of the global surgical package, the endoscopic base code, the imaging family, the conversion factor and the three values for the OPPS imaging cap | `PPRRVU<year>_<month>_nonQPP.txt` | `PPRRVU<year>_<month>.txt` |
| Values for QPs | The QP conversion factor and the QP values for the imaging cap | `PPRRVU<year>_<month>_QPP.txt`: only the codes with status A, C, R or T | Columns of the same file |
| `GPCI<year>.csv` | The three GPCIs of each contractor and locality | With the 1.0 work floor | For January to March, with the floor; `RVU27A` also lists the work GPCI without it |

- The fixed-width file is read rather than the comma-separated one, whose column names are spread over five rows and repeat. Its lines start with a few header lines (`HDR`) that state copyrights, including the American Dental Association's for the dental codes, which start with D. Dental rows, and the descriptions of dental codes, are read only while an Admin confirms the ADA license ([dental content](../data-licensing.md#dental-content)); no other description is read from it.
- Each indicator must be one of the values the layout defines, so a shifted column is refused rather than read wrongly.
- CMS lists some services before assigning their codes, under stand-ins such as a G followed by three X's; those rows are skipped.
- Without an accepted license, rows with Level I codes or modifiers are dropped (CPT-09). Professional-component rows carry a Level I modifier, so without a license only global and technical-component rows remain. With one, they load once an Admin accepts the license text CMS shows for the file ([decision 0046](../adr/0046-level-one-rows-of-directly-linked-files.md)).
- The GPCI file's work column names the floor: the 2026 file notes that the 1.0 floor was extended through January 1, 2027 (Section 6208 of the Continuing Appropriations Act, 2026). H.R. 1520 extends it through March 31, 2027 (S21, Sec. 301), and `RVU27A`, as updated 2026-12-17, lists the work GPCI both ways, though its note still says that 2027 has no floor; Breaking B reads the floored one for January to March. From April it reads the one column a file then has, and holds a file with both for an Admin. RVU26A, published while the floor ran only through January 31, 2026, lists the work GPCI both without and with it; Breaking B reads the floored one, which that extension makes right for every 2026 date.

## Formula

`[(work RVU x work GPCI) + (PE RVU x PE GPCI) + (MP RVU x MP GPCI)] x conversion factor` (S2, 20.1)

PE is practice expense and MP malpractice. The PE RVU is the facility or the non-facility one.

The worked example in S2 (20.1.B) contradicts its own formula, so it is never a test value.

## Conversion factors

| Dates of service | QP | Not QP | Source |
| --- | --- | --- | --- |
| 2026 | 33.5675 | 33.4009 | Every row of `RVU26D` |
| January to March 2027 | 33.5691 | 33.4002 | Every row of `RVU27A`, as updated 2026-12-17 |
| From April 2027 | 32.9548 | 32.6286 | S5, which calls them estimates |

H.R. 1520 raises payment for services from January 1 to March 31, 2027 by 1.864 percent for QPs and 2.365 percent for others (S21, Sec. 304). The engine uses the factor in the loaded release, and a release serves only its quarter, so April 2027 has no price until `RVU27B` loads.

## Facility and non-facility rates

The place of service on the claim sets the rate; S2 (20.4.2) lists the settings for each. Exceptions:

- A clinician's service to a hospital's inpatients and outpatients: always the facility rate.
- What a hospital bills itself, such as outpatient therapy: always the non-facility rate, which contractors pay "on institutional claims for services performed in the provider's facility" (S8, 10).
- The professional component of diagnostic tests: both rates are the same.

### Hospital patients

Medicare pays the hospital and the clinician separately, each for what it bills ([decision 0075](../adr/0075-parts-of-a-service.md)). Some services are the hospital's to bill, whoever furnishes them: the technical component of a test for its inpatients and outpatients (S20, 20.2.1), and a service incident to a physician's (the relative value file's layout, PC/TC indicator 5). So are the drugs, imaging drugs and supplies given there ([42 CFR 410.42(a)](https://www.ecfr.gov/current/title-42/section-410.42)), which have no clinician's estimate. Breaking B decides by the setting, the modifier and the professional and technical component (PC/TC) indicator:

| Service | Hospital outpatient department | A facility that may not be a hospital |
| --- | --- | --- |
| Technical component (TC, or indicator 3); incident to a physician's (5) | Paid nothing, when the OPPS pays or packages the code | Priced, labeled `hospital_patient` |
| Both components, billed without a modifier (1) | The clinician is paid the professional component; the hospital the technical one, under the OPPS or, for status indicator A, here | Priced, labeled |
| Both components in one amount (4) | Priced, labeled | Priced, labeled |
| Therapy (7) | The hospital's own (status indicator A) | Priced, labeled |
| Interpretation of an abnormal smear (8), paid for inpatients only | Paid nothing | Priced, labeled |

Where [addendum B](opps.md#release-files) leaves a code to this fee schedule (status indicator A), the hospital itself is paid the amount, at the non-facility rate and the standard conversion factor ([decision 0075](../adr/0075-parts-of-a-service.md)). The practitioner type, participation, Merit-based Incentive Payment System (MIPS) adjustment and Alternative Payment Model (APM) status entered are the clinician's and do not change it. A service with both components may not be billed whole in a hospital's outpatient department (S18, 20.3), so it is priced as two parts. The professional component has a row with a CPT modifier: without CPT content, the clinician's part has no amount (`level_i_rows_filtered`), and the hospital's is still priced.

In an ambulatory surgical center, the same holds for a service on the center's lists: contractors deny its technical component, and the service billed whole, from anyone but the center ([Medicare Claims Processing Manual, chapter 14](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c14.pdf), 60.2, retrieved 2026-12-26). The clinician is paid the professional component.

Indicator 8 is also paid nothing outside a facility and in an ambulatory surgical center.

A [critical access hospital](critical-access.md) that bills for its clinicians is paid 115 percent of Medicare's share of the facility rate for them, and its cost for the rest.

## Policy indicators

S3 documents the contractors' database. Whether the public files use the same values is checked when one can be opened.

| Indicator | What it decides |
| --- | --- |
| Status | Whether and how the service is paid (PS-08) |
| Global surgery | Days of related care included in the payment |
| Professional and technical component | Whether the service splits into components. Under 6, a laboratory physician's interpretation: its professional component row is paid here, while the clinical laboratory fee schedule pays the test |
| Multiple procedure | Which reduction applies |
| Bilateral | Whether the 150 percent adjustment applies |
| Assistant, co-surgeon, team | Whether more than one surgeon may be paid |
| Imaging cap | Whether the hospital outpatient payment limits the technical component |

Status values (S3, 30.2.2):

| Status | Meaning for the estimate |
| --- | --- |
| A, R | Paid; R has special coverage instructions |
| T | Paid only when the same provider bills no other fee schedule service that day |
| B | Bundled: no separate payment |
| P | Bundled when incident to a physician service that day; otherwise paid under another system, if covered |
| C | Priced by the contractor (PS-03): from its [published fees](contractor-fees.md) where loaded |
| J | Anesthesia: see [Anesthesia](anesthesia.md) |
| E, X | Not paid under this fee schedule; another system may pay |
| I | Medicare uses another code |
| M | Reporting only |
| N | Not covered |

## Multiple and bilateral procedures

From S3 unless noted. Each payment is the lower of the charge and the adjusted amount.

| Indicator | Reduction |
| --- | --- |
| 0 | None |
| 2 | Rank by fee schedule amount: 100 percent for the first, 50 percent for the second to fifth, then by report |
| 3 | Endoscopies with the same base, each unit apart: full amount for the highest, then each other one's amount above the base; the family is then ranked with other procedures |
| 4 | Diagnostic imaging: technical component reduced 50 percent, professional component 5 percent |
| 5 | Therapy: practice expense reduced 50 percent |
| 6 | Diagnostic cardiovascular: technical component reduced 25 percent |
| 7 | Diagnostic ophthalmology: technical component reduced 20 percent |

Which services reduce each other, and which one is paid in full:

| Indicator | Same patient and | Paid in full |
| --- | --- | --- |
| 2, 3 | Physician or group, session or day (S2, 40.6) | The highest fee schedule amount |
| 4 | Physician, session and day (S9) | The highest technical component and, separately, the highest professional one |
| 5 | Billing provider and day, across therapy disciplines (S11); units of one code count as well (S8, 10.7) | The unit with the highest practice expense RVU; of equals, the higher charge, then the first entered (an assumption: [open items](../open-items.md)) |
| 6, 7 | Physician or group, and day, each indicator apart (S10) | The highest technical component |

- The facility or non-facility rate is chosen first (S2, 40.6.A).
- Under 4, contractors take one day's services as one session unless the provider used the CPT modifier for a distinct service, "in which case the reduction does not apply" (S9, requirement 7747.4). Once an Admin confirmed that modifier ([decision 0021](../adr/0021-payment-modifiers.md)), a line with it is a session of its own, with the label `separate_imaging_session`. S9 does not name XE, XP, XS or XU, so an imaging line with one is ranked as entered and its modifier is reported as not evaluated.
- For 4, 6 and 7, a service billed with both components (PC/TC indicator 1) is priced as two, using its TC row, and its components, reduced as needed, added together again (S9, S10). A technical-only code (indicator 3) or a TC modifier is all technical component; a professional-only code (indicator 2) or the professional component row of CMS's file is all professional. S10 (requirement 7848.13) splits a global-only code (indicator 4) into its professional-only and technical-only codes. CMS's file does not name them, but lists them right after it, and its layout (RVU27A.pdf, attachment A) says their total relative values equal the global-only code's. Breaking B takes the codes that follow only when their work, practice expense and malpractice values add up to it exactly and one of them is technical-only. A family with more than one unit that includes a global-only code with several technical-only codes, which S10 ranks one by one without saying what that does to the test billed alone, or a global row with no TC row, gets no allowed amount: _not implemented in this release_. Under 6 and 7, a professional-only line of such a family is still estimated, since its professional component is paid in full (S10, requirement 7848.6).
- Under 6 and 7, CMS ranks the technical components of separate claims for the same beneficiary, billing provider and date (S10, requirement 7848.5). In a bulk 837 file, a line ranks with the same indicator's lines of earlier claims linked to it ([bulk and EDI](../bulk-and-edi.md#claims-linked-in-a-file)). An earlier claim's technical component that is the highest, or equal to this line's highest, is taken as paid in full, so each of this line's units is reduced. Where this line's is higher, it is estimated in full, and the check says that CMS would reduce the earlier claim's instead, which was estimated before, in full. Imaging is not ranked across claims: S9 ranks one practitioner's session, which the file does not give, so the check says the earlier claims had imaging that day.
- A line refused for a modifier the code set does not list or that is not valid on the date is still billed with its code, so the lines it would rank with get no allowed amount (`linked_line_unavailable`) rather than one that leaves it out.
- The imaging cap comes after the reduction: the lower of the cap and the reduced amount (S10), for each unit, since each unit is reduced on its own.
- S9 and S10 have worked examples that can serve as tests, with synthetic codes. S9 gives the professional reduction of its time; S3 has the current one.
- Surgeries rank by their fee schedule amounts, before the shares of split care and of co-surgeons, which are taken of the reduced amount (S2, 40.6.C.10, 40.4 and 40.8.C).
- Surgeries of equal amounts rank by billed charge (S2, 40.6.C).
- A bilateral procedure with bilateral indicator 1 pays 150 percent, rounded once, and is ranked as one amount (S2, 40.6.C and 40.7). Billed as RT and LT lines, the right side is paid the rounded half and the left the rest.
- CMS wants surgery on both sides as one line of 1 unit with the bilateral modifier; a diagnostic procedure may also be an RT and an LT line ([NCCI Policy Manual, 2027, chapter I](https://www.cms.gov/files/document/medicare-ncci-2027-policy-manual-ch1.pdf), section V; S2, 40.7.B). RT and LT lines are 2 units, so where the code's [unit limit](coding-edits.md#how-breaking-b-applies-them) is 1 a day, both are denied. The worksheet therefore advises the one line, naming the modifier once an Admin has confirmed it.
- Each adjusted amount rounds to the nearest cent (S2, 40.4.B, 40.6.C.17 and 40.7), so a chain of adjustments rounds at each step: the assistant share, then the practitioner share, then the nonparticipating share each round in turn. CMS states no other order of rounding for these chains.

## Surgical assistants and co-surgeons

| Role | Payment |
| --- | --- |
| Physician assisting at surgery | 16 percent of the surgical amount (S2, 20.4.3) |
| Physician assistant, nurse practitioner or clinical nurse specialist assisting (AS) | 85 percent of that, so 13.6 percent (S2, 110.2 and 120.1) |
| Each co-surgeon | 62.5 percent (S2, 40.8) |
| Surgical team | By report under team surgery indicator 1 or 2, so not estimated; under 0, the first claim in full (S2, 40.8.C) |

The co-surgeon and team indicators decide whether two surgeons or a team may be paid (S2, 40.8.C): under 0, only the first claim is paid, in full; under 1, the payment above needs documentation; under 2, it applies; 9, the concept does not apply. An assistant is not generally paid when two surgeons or a team are (S2, 40.9).

## Global surgery and split care

The relative value file gives each code's preoperative, intraoperative and postoperative shares of the global surgical package, as fractions (positions 107 to 115 of the layout in each release, S1). A code without a postoperative period has none (S2, 40.4.B).

| Service, by its CPT modifier | Payment (S2, 40.4) |
| --- | --- |
| Preoperative care only | Fee schedule amount × preoperative share |
| Surgical care only | Fee schedule amount × (preoperative + intraoperative share) |
| Postoperative care only | Fee schedule amount × postoperative share; divided by days where physicians share it |
| Return to the operating room for complications | Fee schedule amount × intraoperative share; the full amount for a code without shares |
| Unusual services | The fee schedule amount without documentation; with it, the contractor may pay more |
| Reduced services | Priced by the contractor from the documentation; not without it |
| Discontinued procedures | No rule: chapter 12 sets no physician fee schedule payment for them, so there is no role to confirm, and a line with the modifier stays unpriced with _modifier_rule_unconfirmed_ |
| Visits and procedures paid apart from the package, and those that change no amount (S2, 20.5) | The fee schedule amount |

Each share is multiplied and rounded to the nearest cent.

## New rules in 2027

From S5, for services from January 1, 2027:

- **Same-day visit and procedure.** From 2027-01-01, an office or outpatient visit billed with its CPT modifier on the same day, for the same patient and by the same rendering and billing provider, as a procedure with global period 000 and multiple procedure indicator 2 or 3, is ranked with those procedures (S5; S15, requirements 1 to 1.1.4). The highest-valued service is paid in full; each other procedure half, as the multiple surgery rule pays it; each other visit 20 percent less. A single procedure below a single visit is also paid 20 percent less. Endoscopy families are priced as before. S15 names the visits by two ranges of Level I codes; the list in S5 names nine codes too, but one of them lies outside those ranges and the last code of the first range is missing, which reads as a misprint. Breaking B follows S15.
- **Visit complexity.** G2211 ends. Modifier B1 on an office, outpatient, home or residence visit raises its payment by 16 percent; B2, for practitioners in a Medicare Accountable Care Organization (the Shared Savings Program, ACO Primary Care Flex or LEAD), by 32 percent (S5, 91 FR 71098 to 71104). G2211's limit stays: a visit billed with the CPT modifier for a separate visit gets neither, unless the same practitioner also gave a vaccine or a preventive service that day (S5, 91 FR 71104). S22 names the visits and lists those services.

## Practitioner type

| Type | Percent of the physician amount |
| --- | --- |
| Physician assistant | 85 (S2, 110) |
| Nurse practitioner, clinical nurse specialist | 85 (S2, 120) |
| Certified nurse-midwife | 100 since 2011 (S2, 130.1) |
| Clinical psychologist | 100 (S12) |
| Clinical social worker | 75 (S2, 150) |
| Marriage and family therapist, mental health counselor | 75 of the clinical psychologist amount (S2, 240 and 250) |

The percentage applies to what a physician would be paid, so after the assistant's 16 percent (S2, 110.2 and 120.1).

Since January 1, 2022, therapy provided wholly or partly by an assistant (modifier CQ or CO) pays 85 percent of what Medicare would otherwise pay. This comes last, right before sequestration (S8, 20.1).

## Participation and the limiting charge

- A nonparticipating provider's amount is 95 percent of the fee schedule amount (S2, 20.4.1).
- The limiting charge is 115 percent of that (S4, 30.3.12, part 3). CMS's example: $2,000 participating, $1,900 nonparticipating, $2,185 limiting charge.
- Assignment is mandatory for the practitioners in the table above and for clinical psychologists, so no limiting charge applies to them (S2, 110.4, 120.3, 130.1, 150, 170.1, 240 and 250).

## Preventive services

- **No cost sharing.** Medicare pays the full amount of the preventive services S16 names, without the deductible or coinsurance. S17 lists their codes.
- **A colorectal cancer screening that becomes diagnostic or therapeutic** (modifier PT): no deductible, and coinsurance of 15 percent from 2023 through 2026, 10 percent from 2027 through 2029 and none from 2030 (S16, 410.152(l)(5)(i); S18). PT on one listed line of a practitioner's claim covers every service S19 lists that was performed that day: codes of the CPT surgery section, sedation (G0500), and one anesthesia and one other sedation code, which Breaking B reads from S19 and an Admin confirms. S18 says of sedation that only the deductible is waived; S19, which lists it, gives it the lower coinsurance, which Breaking B follows ([decision 0057](../adr/0057-screening-became-diagnostic.md)).

## Shortage area bonus

A physician's professional service in a primary care Health Professional Shortage Area (HPSA), or a psychiatrist's in a mental health one, earns 10 percent of the amount Medicare pays, quarterly. Only one bonus applies per service. ZIP codes on CMS's yearly lists earn it automatically; other qualifying locations need modifier AQ (S7).

## How Breaking B prices it

- **Row.** A modifier with its own row, such as TC, picks that row; otherwise the global row prices the line. A technical component without a row of its own, or a code without a global row, is unpriced with the reason.
- **Status.** A and T are priced; R is priced from the published values and labeled, as CMS's national payment amount file prices it (S13); the layout adds that coverage is restricted, and that the contractor prices a covered R service. An R row without relative values, as every dental row is, has no row in the national payment amount file and goes to the contractor like C. B and P give no separate payment and I, M and N no payment, each with its reason. A P supply that the equipment fee schedule lists, such as diabetic test strips, is priced there instead: the layout says it is part of a physician's service, or else "paid under the other payment provision" ([equipment](dmepos.md#inputs-limits-and-validation)). C is priced from the [contractor's published fees](contractor-fees.md) for the place where they are loaded, and otherwise left to the contractor (PS-03, PS-09). J goes to [anesthesia](anesthesia.md); E and X to other payment systems.
- **Reference amounts (PS-10).** The layout documents no status's values for reference use: where status B shows RVUs, "they are not used for Medicare payment", and status P has none. So a line Medicare does not pay says that CMS publishes no reference value.
- **Status T.** Not paid when the same day has another line priced under this fee schedule. Another injection does not count as such a service: the layout does not say, so this is an assumption ([open items](../open-items.md)).
- **Formula.** Rounded to the cent once, at the end. Without a ZIP code, every GPCI is 1 and the amount is labeled national. A ZIP code that spans localities needs its last four digits, and the locality then cites the row of the nine-digit file that gives it.
- **Settings.** When none is entered, every priced line has a facility and a non-facility estimate, labeled where CMS marks the setting as rarely used. Only an 837P place of service chooses one ([bulk and EDI](../bulk-and-edi.md#facility-and-non-facility-rates)); the worksheet and API take the setting entered ([known limitations](../known-limitations.md)). An ambulatory surgical center (setting `asc`, place of service 24), offered for codes on CMS's ASC lists, takes the facility rate, and the center's own payment is [estimated apart](asc.md).
- **QP status.** When the release has values for QPs, as CMS's do from 2026, and the status is unknown: a QP and a not-QP estimate, each with its own totals and deductible scenarios (ADJ-10). A line can override the worksheet's status.
- **CPT modifiers.** A Level I modifier prices only once an Admin has confirmed the rule it triggers ([decision 0021](../adr/0021-payment-modifiers.md)); any other leaves the line unpriced with the reason, as does every Level I modifier while CPT content is off. The one for a distinct service changes a fee only for [imaging](#multiple-and-bilateral-procedures); a modifier confirmed only as able to bypass a [code pair edit](coding-edits.md) says nothing of the fee, so its line stays unpriced. A modifier the code's indicators rule out (indicator 9, or split care on a code without shares) leaves the line unpriced as invalid; a row loaded before the shares were read has a fee schedule amount and no allowed amount, with the reason.
- **Older imaging equipment.** CT takes 15 percent off the technical component, FX (X-ray on film) 20 percent and FY (computed radiography) 10 percent, before every other adjustment (S20, 20.2.4 to 20.2.6). It is taken from a technical-component line, or from the technical part of the whole service; the amount taken off is rounded to the cent, which no CMS source states. The code is not checked against CMS's lists, and two of the three on one line are refused.
- **Reductions,** in order: older imaging equipment, status T, bilateral, multiple procedures, split care or a return to the operating room, co-surgeons, the imaging cap, the assistant, the practitioner's share, participation, and the lesser of the charge. The lines entered for the day are one billing provider's. Therapy, cardiovascular and ophthalmology services rank together whoever gave them; surgeries and imaging rank with the lines of the same practitioner type, taken as one practitioner's. AS or a confirmed assistant modifier marks an assistant's line, which the surgeon's reductions do not count. Bilateral pairs are RT and LT lines of one unit each, or, under indicators 1 to 3, one line of 2 units, or one line of 1 unit with the confirmed bilateral modifier: 150 percent under indicator 1, each side in full under 3, the amount for one code under 0 and 2. Two sides paid as one code are one service in the diagnostic imaging, cardiovascular, ophthalmology and therapy reductions; under indicator 3 each side is its own. Under indicators 0, 1 and 2, the two sides together pay the lesser of their total charge and the bilateral amount: each side can use the other's charge above its amount. Under indicator 3, each side is capped by its own charge, and 2 units are one procedure for the multiple procedure ranking. Surgeries on one day are ranked together whatever their session (chapter 12, 40.6.A); a return to the operating room for complications is not ranked, since the complications rule alone prices it (40.4.C and 40.6.D). Nor are the bilateral rules applied to a return on a later day than the original surgery (40.4.C). The original surgery's date is known only when it is entered with the return, as a surgery of the same practitioner on the same date; otherwise the return is taken as a later day's, and the check says so. Imaging is ranked only within one session. Lines entered with different settings or qualifying statuses are still ranked, paired and capped together, in each combination of setting and status that the totals show, with ties broken in the order the lines were entered. A line whose amount differs between those combinations, because another line's setting or status is not entered, is left unpriced with that reason. If only its amount before the charge cap or its limiting charge differs, the line is priced, but its charge is not compared and no limiting charge is shown, with that reason. Under co-surgeon or team indicator 0, the line is taken as the first claim and labeled. A team under 1 or 2 is priced by report, so unpriced. Postoperative care shared by days, and an assistant with two surgeons or a team, are not implemented.
- **Global package.** A visit an Admin confirmed for the same-day reduction below, entered with a surgery by the same practitioner whose global window holds its date (the day of a 000 surgery, that day through 10 days after for 010, the day before through 90 days after for 090; S2, 40.1.E), is unpriced with _in_global_package_, unless it has a confirmed modifier for separate payment (S2, 40.4) or the 2027 same-day modifier. Other lines, except diagnostic tests (S2, 40.1.B), are partly checked, since a surgery on an earlier claim may hold them ([decision 0062](../adr/0062-global-surgical-package.md)).
- **Same-day visit reduction (2027).** Breaking B reads the visits and modifier from S15 while CPT content is enabled, and an Admin confirms them as for the payment modifiers ([decision 0021](../adr/0021-payment-modifiers.md)). A confirmed visit with its modifier joins the day's 0-day surgeries in the multiple procedure ranking, by fee schedule amount; the reductions above follow. Until both are confirmed, when a 0-day surgery and a line that may be such a visit (one whose row has global period XXX and multiple procedure indicator 0, as each visit S15 names has, with a modifier paid apart from the global package or a Level I modifier no Admin confirmed) share a day, every possible visit and every surgery the multiple surgery rules rank that day (not a return to the operating room, which is not ranked) is left unpriced with the reason, not paid in full. A surgery of another global period on the same day leaves those lines unpriced: S15 names 0-day surgeries only. Each unit of a visit ranks on its own. Visits do not count toward the sixth and later surgeries paid by report (40.6.C.12).
- **Visit complexity (to 2026).** G2211 is denied when every visit it goes with that day has the CPT modifier for a separate visit. From 2025, a vaccine or a preventive service by the same practitioner on the same request keeps it paid (S2, 30.6.19). Until an Admin confirms the lists that decide this, the amounts are before the edit.
- **Visit complexity (2027).** The visits and the CPT codes among the services that keep the increase are read from S22 and confirmed as the other lists are. B1 or B2 multiplies the visit's amount, rounded to the cent, after the multiple procedure ranking, since S15 ranks by fee schedule amount, and before the practitioner's share and participation. On any other code, or both on one line, they leave the line unpriced as invalid. Beside a line for a listed service on the same request, given that day by the same practitioner, a separate visit keeps the increase; otherwise it is priced without it, with the reason. A G2211 line from 2027 says to put the modifier on the visit.
- **Participation.** Nonparticipating: 95 percent. On a claim that is not assigned, the limiting charge is 115 percent of that rounded amount, rounded to the cent. CMS's payment amount file layout describes one multiplication by 109.25 percent instead (PF27PA, retrieved 2026-12-16), but the limiting charges in contractors' published fee schedules follow the rounded chain (checked against WPS for Iowa and First Coast for Florida, 2026-12-16; not compared by a test here); the patient owes the lesser of the charge and the limiting charge, less what Medicare pays, and charge review shows a charge above the limiting charge (CHG-01).
- **Preventive services.** A Level II code S17 lists has no deductible or coinsurance, labeled that Medicare's coverage conditions are assumed met. CPT codes are read from S17 while CPT content is enabled, and an Admin confirms them; until every list is confirmed, what Medicare and the patient pay for a CPT code in none of them is unknown, and its allowed amount is still shown ([decision 0052](../adr/0052-preventive-services.md)). With PT, the lower coinsurance applies to the services S19 lists; a Level II procedure (global period 000, 010 or 090) gets it only for its own PT. A service CMS does not list that carries PT, and, until an Admin confirms S19's two codes, a CPT code that could be one of them, has an unknown split. The list applies from 2026-01-01.
- **Payment factors.** An entered Merit-based Incentive Payment System (MIPS) adjustment, from -9 to 27 percent, and then CQ or CO (85 percent) change Medicare's payment after the deductible and coinsurance and before sequestration, never the patient's cost sharing. On a claim that is not assigned, Medicare pays the patient, so these factors and sequestration reduce what the patient gets back and raise what they owe on balance: CMS's sequestration notice says "Medicare's payment to beneficiaries for unassigned claims is subject to the 2 percent reduction" (S14); for MIPS, see the [open items](../open-items.md). The range is 42 CFR 414.1405(b) and (c)'s: the applicable percent is 9, and a scaling factor of at most 3 applies to increases (read 2027-01-02). CQ needs GP and CO needs GO, or Medicare returns the claim as unprocessable (S8, 20.1), so such a line is unpriced. A QP is not MIPS eligible (42 CFR 414.1310(b)(1)(i)), so the QP estimate has no MIPS adjustment and says that it leaves out the one entered.
- **Shortage area bonus.** For a physician's professional service, not one with AS alone: 10 percent of Medicare's payment after sequestration, shown apart and never in a total (ADJ-03). By the professional and technical component indicator (S2, 90.4.5), a technical component and indicators 3, 5, 7 and 9 earn none; a global service of indicator 1 or 4 is undetermined, since only its professional part earns it. A listed ZIP code earns it; AQ on an unlisted one is labeled claimed, not verified; a mental health shortage area alone is undetermined, since that bonus is for psychiatrists.

## Inputs, limits and validation

- **Inputs:** code, date of service, locality or ZIP code, setting, modifiers, units, charge, practitioner type, participation, QP status, MIPS adjustment, and the other lines that day.
- **Needs claim history (PS-05):** a surgery on an earlier claim whose global period covers the service, and the therapy KX and medical review thresholds, which count the year's earlier therapy claims (S8, 10.2 and 10.3).
- **History:** releases by year on S1; how far back is not checked.
- **Validation:** the local licensed tier compares every amount of S13's releases for 2026 (26A to 26D) and January 2027 (27A), each with its own relative value release, in every locality, both settings and both QP statuses, Level I and Level II rows. One kind is checked otherwise: the non-facility amount S13 lists for an interpretation of an abnormal smear (indicator 8), which S1's layout says is not paid outside a hospital, so there the estimate must be refused ([licensed tier](../development.md#licensed-tier)).

- **Visit complexity:** the local licensed tier compares every visit with B1 and with B2 to the relative values in S23 times the conversion factor, to within a cent of rounding.

## Open questions

1. How the 2027 same-day reduction ranks a visit with surgeries of another global period that day; S15 names 0-day surgeries only.
2. Which status values carry reference amounts (PS-10), and any value added since S3 was revised in 2019.
3. Whether imaging, like indicators 6 and 7, now also counts a group's other physicians.
4. Where the nonparticipating percentage falls against the reductions; Breaking B applies it after them.
5. In which order split care and co-surgeon shares round against the multiple surgery reduction. Each adjusted amount rounds to the cent (40.6.C.17), so the order can move a cent; Breaking B takes the shares of the reduced amount (40.4.B and 40.8.C).
6. Each unit of a surgery or visit ranks on its own, as in the multiple surgery rules; whether a single 0-day surgery of two units beside a visit is the "exactly one" surgery of S15's exception (requirement 1.1.4).
7. Whether CMS ranks a visit with B1 or B2 by its amount before or after the increase in the 2027 same-day reduction, and rounds before or after it.
8. Whether the MIPS adjustment comes before sequestration, and whether the shortage area bonus is 10 percent of the payment before or after it ([open items](../open-items.md)).

## Related

- [Anesthesia](anesthesia.md)
- [Clinical laboratory fee schedule](clinical-lab.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
