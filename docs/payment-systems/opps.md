# Hospital outpatient prospective payment system (PS-OPPS)

How Medicare Part B pays hospitals for outpatient services under the Outpatient Prospective Payment System (OPPS), and how Breaking B prices it. The hospital's payment is separate from the physician's: a hospital outpatient line gets both estimates, each on its own claim with its own total, never added ([PS-04](../../specs/02-application/spec.md#4-payment-systems), [decision 0039](../adr/0039-opps-pricing.md)).

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Status indicators](#status-indicators)
- [Payment](#payment)
- [Packaging](#packaging)
- [Multiple procedures](#multiple-procedures)
- [Cost sharing](#cost-sharing)
- [Off-campus departments and older imaging equipment](#off-campus-departments-and-older-imaging-equipment)
- [Changes in 2027](#changes-in-2027)
- [How Breaking B prices it](#how-breaking-b-prices-it)
- [Validation](#validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-12, S12 to S14 on 2026-12-18, and S15 on 2027-01-01.

| Ref | Source |
| --- | --- |
| S1 | [OPPS quarterly addenda](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates) |
| S2 | [Medicare Claims Processing Manual, chapter 4](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c04.pdf) |
| S3 | [Calendar year (CY) 2026 OPPS and ambulatory surgical center (ASC) final rule, 90 Federal Register (FR) 53448](https://www.federalregister.gov/documents/2025/11/25/2025-20907/medicare-program-hospital-outpatient-prospective-payment-and-ambulatory-surgical-center-payment) |
| S4 | [CMS-1834-FC, the CY 2026 final rule's addenda and facility-specific impacts](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices/cms-1834-fc), and [CMS-1850-FC for 2027](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices/cms-1850-fc) |
| S5 | [Provider Specific Data for Public Use in Parquet format](https://www.cms.gov/medicare/payment/prospective-payment-systems/provider-specific-data-public-use-parquet-format) |
| S6 | [Medicare Learning Network (MLN) article MM14683: deductible, coinsurance and premium rates for 2027](https://www.cms.gov/files/document/mm14683-medicare-deductible-coinsurance-premium-rates-cy-2027-update.pdf) |
| S7 | [2027 OPPS and ASC final rule fact sheet](https://www.cms.gov/newsroom/fact-sheets/calendar-year-2027-hospital-outpatient-prospective-payment-system-opps-ambulatory-surgical-center-0) |
| S8 | [CMS Pricer source code and software](https://www.cms.gov/pricersourcecodesoftware): OPPS Pricer 2026.2 v2.16.0, Java source code, read for its rules and run to compare amounts ([testing](../specification/testing.md#cms-pricer-programs)) |
| S9 | Inpatient prospective payment system (IPPS) final rule pages for [fiscal year (FY) 2026](https://www.cms.gov/medicare/payment/prospective-payment-systems/acute-inpatient-pps/fy-2026-ipps-final-rule-home-page) and [FY 2027](https://www.cms.gov/medicare/payment/prospective-payment-systems/acute-inpatient-pps/fy-2027-ipps-final-rule-home-page): tables 3 (wage index by CBSA) and 4A (out-migration adjustment by county), read 2026-12-13 |
| S10 | [Hospital Enrollments](https://data.cms.gov/provider-characteristics/hospitals-and-other-facilities/hospital-enrollments) on `data.cms.gov`, monthly, through the site's catalog ([decision 0043](../adr/0043-catalog-discovery.md)), read 2026-12-13 |
| S11 | [Integrated Outpatient Code Editor (I/OCE) quarterly release files](https://www.cms.gov/medicare/coding-billing/outpatient-code-editor-oce/quarterly-release-files): the V27.3 data files and the specification they carry (version 27.3, October 2026), read 2026-12-17 under CMS's license for their American Medical Association (AMA) and National Uniform Billing Committee (NUBC) content |
| S12 | [CY 2027 OPPS and ASC final rule, 91 FR 70284](https://www.federalregister.gov/documents/2026/11/06/2026-22739/medicare-program-hospital-outpatient-prospective-payment-and-ambulatory-surgical-center-payment) |
| S13 | [Change Request 13958](https://www.cms.gov/files/document/r13958cp.pdf): the January 2027 drug price files |
| S14 | [CMS's guidance on the 340B modifiers](https://www.cms.gov/sites/default/files/2026-12/revised-340b-modifier-guidance_2026.pdf), dated December 18, 2026 |
| S15 | The I/OCE program, V27.3 and V28.0 for Java, from the page of S11, run to compare what it packages and discounts ([testing](../specification/testing.md#cms-pricer-programs)) |
| S16 | [2027 annual policy files](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/annual-policy-files/2027) and [2026's](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/annual-policy-files/2026-1): the supplemental and transitional wage index lists, read 2027-01-02 |

## Release files

| Dataset | File | What Breaking B reads |
| --- | --- | --- |
| `opps` | Addendum B (S1), quarterly | Each code's status indicator (SI), Ambulatory Payment Classification (APC), payment rate, national and minimum unadjusted copayment, and the adjusted copayment. A copayment of `.` or none means the minimum applies: 20 percent of the rate rounded to the cent, sometimes slightly more, or $0.00. Most rows are Level I, so a release without an accepted license drops them (CPT-09) |
| `opps-apc` | Addendum A (S1), quarterly | Each APC's title, SI, rate and copayments: the rates composite and comprehensive payments use. A New Technology APC is one whose title starts so |
| `opps-rule` | The final rule's addenda (S4), yearly | Addendum J's rank for choosing a claim's primary comprehensive service and its complexity adjustments, addendum M's composite assignments, and addendum R's hospitals subject to the 340B remedy offset. Its own addenda A and B, read as the quarterly ones are, for January to March until that quarter's are loaded ([decision 0053](../adr/0053-opps-2027.md)) |
| `opps-hospitals` | The facility-specific impact file (S4), yearly | Every hospital by CMS Certification Number (CCN): name, core-based statistical area (CBSA), wage index after reclassification, CMS's cap and transition, whether it is a rural sole community or essential access community hospital, and from 2027 its cost-of-living factor |
| `opps-drug-costs` | The final rule's cost statistics (S4), yearly from 2027 | For a drug acquired under the 340B program: hospitals' average cost for it, which shows that its rate is that cost |
| `opps-wage-index` | The supplemental and transitional wage index lists (S16), yearly | For a hospital the impact file leaves out, until its Provider Specific File record for the year is out: the prior year's wage index, and the special wage index of a hospital the transitional exception covers ([decision 0090](../adr/0090-yearly-wage-index-lists.md)) |
| `part-b-drugs` | The quarterly drug price file ([Part B drugs](part-b-drugs.md)) | For a drug acquired under the 340B program: whether CMS set its limit from the drug's price, and the file's notes |
| `asc-wage-index` | The ASC wage index archive, yearly ([ASC](asc.md#release-files)) | Without a hospital: each area's wage index before reclassification, and each county's CBSA |
| `zcta-county` | The Census Bureau's 2020 ZCTA to county relationship file ([decision 0041](../adr/0041-zip-code-areas.md)) | Without a hospital or a CBSA: the counties of each ZIP Code Tabulation Area (ZCTA) |
| `opsf` | The outpatient Provider Specific File (S5), about quarterly, in Parquet, from July 2025; each archive covers its month onward. January 2026's holds no outpatient file, so October 2025's covers those dates | Each provider's latest record: CCN, National Provider Identifier (NPI), effective and termination dates, provider type, the hospital quality indicator (`1` met or not required, blank not met), and what the wage index of a hospital the impact file leaves out is worked out from: the waiver and special payment indicators, the actual, wage index and payment CBSAs, the special wage index, the state and county codes, and the supplemental wage index and its flag, as S2 section 50.1 defines them. The CCN is kept as CMS writes it, 6 to 11 characters, though section 50.1 gives it 6 |
| `ipps-wage-index` | Tables 3 and 4A of each IPPS final rule (S9), yearly | For a hospital the impact file leaves out: each CBSA's wage index and reclassified wage index in each state, each state's rural floor (its rural row) and imputed floor, and each county's out-migration adjustment. FY 2026's tables are the OPPS's for calendar year 2026 (S3, section II.C) |
| `hospital-enrollments` | CMS's Hospital Enrollments (S10), monthly | The name of each enrolled hospital by CCN, for search and the estimate |
| `ioce` | The I/OCE quarterly data files (S11), quarterly; CMS serves them through its license page, so they load once an Admin accepts its terms ([ING-21](../../specs/02-application/spec.md#7-cms-data-ingestion)) | The versions and the dates each covers; each code's bilateral kind, whether it is a device-intensive procedure and the device's part of its rate, and which [off-campus and imaging modifiers](#off-campus-departments-and-older-imaging-equipment) change its payment; the lists [packaging](#packaging) and [cost sharing](#cost-sharing) need, such as what a comprehensive APC leaves out and what Medicare pays in full; the comprehensive procedures' ranks; the procedure each software add-on code goes with; and each modifier that keeps a line out of the multiple procedure discount. Each row gives the first and last version it applies to. Most code rows are Level I, so a release loaded without CPT content drops them (CPT-09) |

A new year's final rule page is added as a landing page by an edit (ING-17). A new year's addenda change many rates at once. They are published like any release; where a change passes the dataset's limits, **Releases** says so and offers **Roll back** ([decision 0072](../adr/0072-large-changes-are-a-note.md)). They wait for an Admin's approval only where automatic publication is off. Dataset details are in the [dataset inventory](../reference/dataset-inventory.md).

## Status indicators

From Addendum D1 and S2, 10.4 and 10.4.1:

| SI | Meaning | Breaking B |
| --- | --- | --- |
| G, J1, J2, K, O1, Q1, Q2, Q3, R, S, S1, T, U, V | Paid by APC, alone or as the claim decides. O1, software as a medical service, starts in 2027 | Priced |
| N | Packaged | Known $0: no separate payment |
| Q4 | Laboratory test, packaged when the claim has a J1, J2, S, T, V, Q1, Q2 or Q3 service | Known $0 on such a claim; otherwise priced under the [clinical laboratory fee schedule](clinical-lab.md) |
| D, E1, E2 | Discontinued, or not paid by Medicare | Known $0: Medicare does not pay |
| B, C, M | Another code for this bill type, inpatient only, or not billable to the contractor | Unavailable: not paid under the OPPS. The claim's other services on the date of a C procedure are not paid either ([Packaging](#packaging)) |
| F, H, H1, L | Paid at reasonable cost or by charge | Unavailable: a rate can be supplied |
| K1, P | Rules this release does not apply | Unavailable: not implemented |
| A, Y | Paid under another fee schedule | No OPPS estimate, except a known $0 where a comprehensive APC on the claim packages it ([Packaging](#packaging)) |

## Payment

For each separately paid line (S2, 10.1.1 to 10.8; S3, sections II.E, II.H and XIV.E; S12, the same sections):

1. **National rate:** Addendum B's rate for the code, or Addendum A's for the APC the claim assigns, at the share a [modifier for an off-campus department or older imaging equipment](#off-campus-departments-and-older-imaging-equipment) leaves.
2. **Quality reporting:** a hospital whose quality indicator is blank did not meet the reporting requirements, and its rate is multiplied by the reporting ratio, 0.9805 for 2026 and 0.9804 for 2027, and rounded. This applies to SIs J1, J2, P, Q1, Q2, Q3, R, S, T, U and V, and not to New Technology APCs.
3. **Rural sole community hospitals:** 7.1 percent more, rounded to the cent before the wage adjustment, as the OPPS Pricer computes it (S8), except SIs F, G, H, H1, K and K1 (S2, 10.6.1) and S1, which the Pricer leaves out (S8). Brachytherapy sources (U) are raised, as the Pricer does, though the yearly rule leaves them out (S3, section II.E); the estimate states that assumption.
4. **Wage adjustment:** 60 percent of the rate is labor-related and multiplied by the hospital's wage index: `rate × 0.6 × wage index + rate × 0.4`, for SIs J1, J2, O1, P, Q1, Q2, Q3, S, T and V. CMS's example for 2026: APC 5071 at $723.47 and a wage index of 1.3697 gives $883.95, or $866.71 at the reduced rate of $709.36 (S3, section II.H). For 2027: $796.21 and 1.4267 give $1,000.06, or $980.45 at $780.60 (S12, section II.H). In Alaska and Hawaii, the 40 percent also takes the [cost-of-living factor](#changes-in-2027).
5. **Units:** the unrounded rate times the units and any [multiple procedure discount](#multiple-procedures), rounded to the cent once, as the Pricer does (S8, `CalculateLineReimbursement2026`).
6. **340B remedy offset:** for a hospital addendum R lists, for SIs J1, J2, P, Q1, Q2, Q3, R, S, S1, T, U and V, the line's amount is multiplied by 0.9951 for 2026 (Addendum B notes) and 0.9804 for 2027 (S12), and rounded again, as the Pricer applies it (S8). New Technology APCs keep their fixed rates (S3, 90 FR 53721; S8).

Separately paid drugs and biologicals (G, K) are paid at the national rate, not wage adjusted; from 2027, one acquired under the [340B program](#changes-in-2027) is paid less. Outlier payments need the hospital's charges and cost-to-charge ratio, so they are flagged, not calculated (PS-06).

## Packaging

The claim decides which lines are paid. Breaking B looks at every line the request gives for the same hospital, each with its own date, in this order; first, though, a claim with an inpatient-only procedure (SI C) follows S2, 180.7: the other services on its date are not paid, a known $0, including a laboratory test or other service another fee schedule would pay on another date, and the rest of the claim is planned with what [an unpaid line still does](#packaging). Two exceptions pay them: the patient died before admission (modifier CA), which Breaking B does not price; and every C procedure that day is a separate procedure, by the I/OCE's list, on a claim with a T service that date or a J1 service, when only the C procedure is not paid (S11, edit 45). What Medicare pays under the physician fee schedule is left out of the plan: a wound care or similar service under a therapy plan (modifier GN, GO or GP), and advance care planning on the date of an annual wellness visit (S11, 5.4). So is a software add-on code without its primary procedure on the claim (edit 106), and trauma activation (G0390) without critical care on its date (edit 76): neither is paid. The steps (S2, 10.2.1, 10.2.3, 10.4 and 10.4.1; S3, sections II.A.2.b and II.A.2.c; S4, addenda J and M):

1. **Comprehensive APC (J1):** the J1 service ranked first by addendum J, or by the I/OCE's files where addendum J leaves one of them out, is paid once at its APC, raised to another APC where a pair of its codes, or two units of one, has a complexity adjustment; the bilateral modifier on the primary service pairs it with itself as a second unit does. A J1 service discontinued before or after anesthesia, or reduced, leaves the claim without a complexity adjustment, and the primary service discontinued before anesthesia or reduced is paid at the terminated share of its APC (S11, 5.6.3). Every other line is packaged, laboratory tests, equipment and other services with SI A or Y among them (S3, section II.A.2.b), except F, G, H, H1, K1, L, O1 and U, unclassified drugs, New Technology APCs, what the I/OCE lists, such as preventive services and ambulance trips, and, beside cranial radiosurgery in one session (APC 5627), its planning (S11, 5.6.3).
2. **Observation (APC 8011, J2):** without a T service on the claim, 8 or more hours of observation with a qualifying visit on the same day or the day before is paid as APC 8011, on the visit with the highest rate; the other visit and observation lines are packaged into it. All the hours belong on one line, dated when observation began: CMS returns a claim with more than one observation line (G0378), so one that would be paid this way is withheld (`observation_lines`). A visit not paid through APC 8011 has its own APC's status indicator, V, in the rules below (S11, 5.6.4 part 1 and edit 51). A direct referral for observation (G0379) is paid only with observation on its date and no other visit, service with status indicator T or V, or critical care (APC 5041) that day; otherwise it is packaged, as status indicator N (S2, 290.5.2). Only the first on a claim is paid (S11, 5.6.4 part 1).
3. **Composites (Q3):** imaging of one family on one date, more than one unit in all, is paid once at the family's APC (8004, 8005 to 8006 or 8007 to 8008), with contrast where any line has it, on the first of its lines on the claim, as the I/OCE program assigns it (S15). The bilateral modifier on a conditionally or independently bilateral imaging code counts as two units; without the `ioce` dataset for the date, a single such line, whose units that decides, is withheld (S11, 5.5.5). Partial hospitalization and mental health services on one date are paid at APC 8010 when their total exceeds APC 5864's rate, on the first of them; training and education for mental health (G0177), always packaged, carries that payment when it comes first (S15). A procedure discontinued before anesthesia or reduced is no composite candidate; it is paid at its own APC (S11, 5.5).
4. **Conditional packaging:** Q1 lines are packaged on a claim with an S, T or V service, Q2 lines on one with a T service, and both when a composite is paid. A Q3 line, and a J2 visit not paid through APC 8011, count as their APC's status indicator in Addendum A, as the I/OCE evaluates them (S11, 5.4.1 and 5.6.4 part 1), unless an earlier step packaged them; without Addendum A for the date, a Q1 or Q2 line on a claim with either is withheld. Of the Q1 and Q2 lines left, only the highest paid is separate, for one unit whatever the units billed (S11, 5.4.1, payment adjustment flag 11). Of equal rates, a Q1 line comes before a Q2 line, then the first on the claim, as the I/OCE program does (S15). When that line's APC has status indicator J1, it packages the claim as in step 1.
5. **Critical care (APC 5041):** packages the services the I/OCE lists with it, on any date of the claim, unless a line has a modifier for a distinct service (XE, XP, XS, XU or the one an Admin confirms); one monitoring service stays packaged even then (S11, 5.4; S15). This is decided after step 2, before composites.

The I/OCE also decides what an unpaid line still does (edits 47 and 49; S15):

| Unpaid line | In the steps above |
| --- | --- |
| An inherently bilateral code billed twice on a date (edit 17, below) | Counts as if it were paid: it packages the other lines, and is then paid nothing |
| Denied by a [code pair edit](coding-edits.md), or on the date of an inpatient-only procedure | A J1 service still packages the claim, a visit still qualifies observation for APC 8011, and a T service still rules APC 8011 out; otherwise it counts for nothing |

Neither counts in the multiple procedure discount.

A packaged line shows a known $0 with the reason, never a missing amount (RES-04), and $0 for the patient: the payment for the other services covers it ([42 CFR 419.2(b)](https://www.ecfr.gov/current/title-42/section-419.2)), so the patient's share of that payment is all there is. Without the `ioce` dataset for the date, or with files loaded before Breaking B read these lists, what only the lists decide is withheld, until the next check for new files reads them again, which takes CMS's page still listing them. Not checked, since a request carries codes only: the revenue code trauma activation needs (edit 76), and the diagnosis and clinical trial codes some services need, such as G2000 (edit 69).

## Multiple procedures

S2 (10.5) discounts multiple surgical procedures furnished during the same operative session: the highest is paid in full, every other at 50 percent. The I/OCE, which assigns each line its discount, splits a claim by date of service and ranks the T procedures on each date by APC payment (S11, 3.1.1 and 5.3); Breaking B does the same within each hospital's claim. A Q1, Q2 or Q3 line paid on its own is ranked under its APC's status indicator (S11, 5.4.1). When one procedure of a day has no estimate, or lacks what its formula needs, the day's other procedures wait for it. CMS's OPPS Pricer applies the formula the I/OCE assigns and truncates each share to eight decimal places (S8, `CalculateDiscountRate`). With D the discount (50 percent), T the share for a discontinued procedure (50 percent, S2, 20.6.4) and U the units, a line is paid this share of its rate times its units (S11, the tables in 5.3.1 and 5.3.2):

| Line | Highest T procedure | Other T procedure | Other paid line |
| --- | --- | --- | --- |
| No modifier that changes the discount | (1 + D × (U − 1)) / U | D | In full |
| Discontinued before anesthesia, or reduced services | T / U | T / U | T / U, including a J1 service paid at its comprehensive APC |
| Bilateral modifier on a conditionally or independently bilateral code | (1 + D) / U | 2D / U | 2 at status indicator S or V, otherwise in full |

A discontinued procedure is ranked at T of its rate, and takes T even when repeated. The bilateral modifier changes nothing on an inherently bilateral code, on a code the I/OCE does not mark bilateral, or on a Q1 or Q2 line paid on its own (S11, 5.4.1). A procedure discontinued after anesthesia is paid in full (S2, 20.6.4).

**Device not used:** before anesthesia, a device-intensive procedure also loses the device's part of its rate, before the discount, and is ranked without it. The I/OCE gives the amounts (S11, payer value code QQ), and the Pricer spreads their sum over every line the claim pays, by national rate, each share rounded to four decimals, and takes only the procedure's own share off (S8, `CalculateTerminatedProcedureDeviceOffset`). Drugs take no share, since the Pricer does not price them. Breaking B does the same, so the deduction shrinks when the claim pays other services.

A repeat procedure, or another modifier the I/OCE marks as not discounted, keeps its line out of the ranking, so the line is paid in full (S11, 5.3.1).

The I/OCE returns or rejects some lines, so Breaking B gives them no estimate (S11, 5.3.1 and its edit list):

- **Edit 37:** a discontinued procedure billed for more than one unit, or with the bilateral modifier on a conditionally or independently bilateral code.
- **Edit 74:** the bilateral modifier on such a code with more than one unit.
- **Edit 17:** an inherently bilateral code billed more than once on a date, by lines or units, rejects every such line, unless each repeat carries a repeat procedure modifier. For a visit (status indicator V), condition code G0 lifts the edit; Breaking B does not take condition codes, so such a visit billed twice is not priced, and the claim's other lines are planned as if it were paid. Without the `ioce` dataset for the date, this edit is not made and the coding edits check says so.

CMS returns the whole claim under edits 37 and 74. Breaking B leaves only the returned line without an estimate and estimates the claim's other lines as if that line were corrected.

The modifiers are those an Admin confirms for each role ([decision 0021](../adr/0021-payment-modifiers.md)): bilateral and reduced services, as for the physician fee schedule, the two discontinued procedure modifiers (S2, 20.6.4) and the two repeat procedure modifiers (S2, 20.6.5). The physician fee schedule does not read the last four. The CPT modifiers that can bypass a [code pair edit](coding-edits.md) change no rate or discount (S11, 4.1), so a line with a confirmed one is priced; beside critical care one does ([Packaging](#packaging)). The code's bilateral kind and the not-discounted modifiers come from the `ioce` dataset, by the I/OCE version that covers the date of service. A line that needs them has no estimate until that dataset loads; lines without such modifiers do not need it. These cases stay unpriced:

- A procedure the I/OCE marks as device-intensive, discontinued before anesthesia, when its files give no amount for the device.
- Both sides of a repeat procedure with status indicator T, for which S11 gives no formula.
- A discontinued or reduced service paid through comprehensive observation APC 8011, for which S11 gives no rule.
- A line with a Level I modifier that has no confirmed role and that the I/OCE does not mark, even with a supplied rate. Without the `ioce` dataset, the reason names the missing dataset instead.

## Cost sharing

From S2, 30.2, and S3, section II.I:

- **Coinsurance:** the copayment's share of the rate: the adjusted copayment where Addendum B lists one below the national copayment and not equal to the cap, which Addendum B lists in that column for a copayment it caps, the final rule's at the year before's deductible (a drug whose coinsurance the Inflation Reduction Act lowers), otherwise the national copayment. Where only the minimum is listed, the minimum's share, or none where it is $0.00: the drugs that prevent HIV, and new drugs that would otherwise be packaged. Medicare's share is 80 percent where the copayment is 20 percent of the rate rounded to the cent, and otherwise 1 minus the copayment over the rate, to six decimals; other drugs with only a minimum take 20 percent, since the Pricer's rates do not include them (S8, `calculateReimbursementRate`). The minimum is rounded to the cent, so for a rate below $0.05 a minimum of $0.00 says nothing and 20 percent applies.
- **Deductible:** subtracted from the adjusted rate first. CMS's example: a $300 adjusted rate at 70 percent with a $100 unmet deductible gives $140 from Medicare and $160 from the patient; met, $210 and $90. Across the claim's services, Medicare takes it first from the one "with the largest national unadjusted coinsurance as a percent of the APC payment", then from the next, whatever their dates, and the contractor applies what is left to services paid another way (S2, 50.2). Percentages are compared to nine decimal places, 20 percent where the copayment is 20 percent of the rate rounded to the cent, and equal ones go by APC number, then as entered (S8, `OrderDeductibleTable`). The Pricer does not price drugs, and no source says when the claims system takes the deductible from them; the estimate takes the hospital's drugs after its other services and states that assumption.
- **Cap:** the copayment for a procedure or service is at most that year's inpatient hospital deductible (S2, 30.2). CMS's OPPS Pricer caps a line at that deductible times its units times its multiple procedure discount rate (S8, `AdjustMaximumNationalReducedCoinsurance`), drug lines included; a composite is one service. The deductible is $1,736 for 2026 (Addendum B) and $1,776 for 2027 (S6). Medicare pays the rest. CMS's example: a $2,000 rate, a $100 deductible not yet met, 55 percent and a $776 cap: Medicare's share of the $1,900 left is $1,045, the copayment of $855 is cut to $776, and Medicare pays the $79 difference too, $1,124 in all; the patient pays $876, the deductible and the capped copayment.
- **Cap for a day with blood:** the coinsurance of a day's blood (status indicator R) and that of the day's most costly procedure or visit (S, T or V) together are at most the inpatient hospital deductible. Medicare pays what is cut from the blood's (S8, `CalculateBloodCoinsuranceToBePaid` and `AdjustBloodCoinsuranceForInpatientLimit`). With several lines of blood, Breaking B leaves what remains of the limit to the first; the Pricer spreads the cut over them, to the same total.
- **Services Medicare pays in full:** the I/OCE lists them, preventive services and a few others: no deductible and no coinsurance, whatever copayment Addendum B gives (S11, 5.11, payment adjustment flag 9). For any other code with a copayment of zero, such as a new drug, the deductible applies. Without the `ioce` dataset, a code CMS [lists as preventive](../adr/0052-preventive-services.md) has no deductible, and for any other with a copayment of zero whether it applies is unknown, so who pays is shown only once the deductible is met.
- **A colorectal screening that became diagnostic or therapeutic** (modifier PT on any line of the claim for a date): no deductible, and the year's lower coinsurance, 15 percent through 2026 and 10 percent from 2027 through 2029, for every service of that date paid under status indicator J1 or T (S11, 5.11, payment adjustment flag 25). As in CMS's OPPS Pricer (S8, `ColonialProcedureCoinsuranceCheck`), the line takes the lower of that and its own share, and the cap still applies. Not checked: that the claim has a colorectal procedure that day, without which the I/OCE returns it (edit 120). See [decision 0057](../adr/0057-screening-became-diagnostic.md).
- **Blood deductible:** when the hospital charges for the blood itself and not only for processing it (modifier BL), the patient pays for the first three units of whole blood or packed red cells in a year, or replaces them (S2, 231.2). How much of that is met needs claims history, so it is not applied: those codes, by the list in CMS's OPPS Pricer (S8), carry the label `blood_deductible`.
- **Units** must be whole: each is one time a service was performed (S2, 20.4), and a drug's are rounded up.
- A line paid at a composite or comprehensive APC takes Addendum A's copayment for that APC. A Q1 or Q2 line paid for one unit is one service.

## Off-campus departments and older imaging equipment

Each modifier leaves a share of the national rate, rounded to the cent before any other step, in the order below, as the Pricer applies them (S8, `PerformApcAdjustments2026`):

| Modifier | Meaning | Rate |
| --- | --- | --- |
| PN | Service in a nonexcepted off-campus department, paid under the physician fee schedule (S2, 20.6.12) | 40 percent, for SIs J1, J2, O1, Q1, Q2, Q3, S, T and V |
| PO | Service in an excepted off-campus department (S2, 20.6.11) | 40 percent for the clinic visit (G0463), for drug administration (APCs 5691 to 5694) from 2026, and for imaging without contrast (APCs 5521 to 5524, 8004, 8005 and 8007) from 2027 (S12, section X.A); otherwise in full. Always in full at a rural sole community hospital |
| ER | Service in an off-campus emergency department (S2, 20.6.18) | In full |
| CT | Computed tomography (CT) scan on equipment that does not meet the current standard (S2, 20.6.13) | 85 percent |
| FX | X-ray on film (S2, 20.6.14) | 80 percent |
| FY | X-ray by computed radiography (S2, 20.6.15) | 90 percent |

- **CT, FX and FY** lower only the codes the I/OCE lists for them (S11, 5.19 and 5.25). A listed scan with modifier CT lowers the one payment of the imaging composite it is part of, whichever line carries it (S11, 5.19.1). On a bone density test, which Medicare pays in full, FX and FY lower the payment as the specification says (S11, payment adjustment flags 23 and 24); the I/OCE program, V27.3, does not pass that reduction on (S15).
- **PN pays in full** what the I/OCE lists: services the law excludes, preventive services, and a procedure on the date a colorectal screening became one (S11, under 5.24.1). Blood, brachytherapy sources and drugs (SIs G, K, R and U) keep their OPPS rates.
- **PN leaves out** the quality reduction, the rural adjustment and outlier payments, and the patient pays 20 percent without the inpatient deductible as a cap (S8, `CalculateLineReimbursement2026`). The wage adjustment and the 340B remedy offset still apply.
- **No estimate, because CMS returns the claim:** two of ER, PN and PO, or two of CT, FX and FY, on one line (S11, edit 102); PN on an emergency department visit or critical care (edit 101).
- **No estimate, because no source settles it:** radiation treatment with PN, which CMS pays through an APC its files do not name; observation paid through APC 8011 for a clinic visit with PO; PN at a hospital in Alaska or Hawaii from 2027; PN on a Level II emergency visit; and one composite payment for services with different department or X-ray modifiers.
- **Without the `ioce` dataset** for the date, a line that needs one of its lists has no estimate. Files loaded before Breaking B read those lists are read again at the next check for new files, while CMS's page still lists them.

On another fee schedule's line for the hospital, such as a laboratory test, PN, PO and ER change nothing (S2, 20.6.12).

Hospitals stopped using the device credit modifiers FB and FC on January 1, 2014, and report the credit with value code FD (S2, 20.6.9 and 20.6.10), so a line with one has no estimate and the reason says what to do.

## Changes in 2027

From S12, as [decision 0053](../adr/0053-opps-2027.md) applies it:

- **Drugs acquired under the 340B program** (section V.C): a hospital reports one of three modifiers on every separately paid drug (S14).

  | Modifier | Meaning | Breaking B |
  | --- | --- | --- |
  | JG | Acquired under the program | SI K: the listed rate ÷ 1.06 × 0.72, which is 28 percent less than the drug's price; a clotting factor keeps its furnishing fee (below); a drug paid at hospitals' average cost keeps its rate, labeled `drug_340b_paid_at_cost` (below). Not valid on a pass-through drug (G) |
  | TB | Acquired under the program, rate not reduced | The listed rate. Valid on a pass-through drug, and on any drug at a rural sole community, children's or cancer hospital |
  | ND | Not acquired under the program | The listed rate |
  | None | Not stated | The listed rate, labeled `drug_340b_modifier_missing` |

  HIV prevention drugs are not reduced. The patient pays 20 percent of the reduced rate. A line with JG has no estimate (`drug_340b_rate_unknown`) where CMS's files do not show what the listed rate came from: biosimilars, limits from the average manufacturer price, Level I codes, and drugs the price file does not list. A new drug paid at its wholesale acquisition cost plus 3 percent is not marked, so its reduced rate is 2.8 percent too low.

  **Clotting factors** are paid a furnishing fee beside the drug, $0.270 a unit in 2027 (section V.B.4), and the listed rate includes it, as the [drug price file's limits do](part-b-drugs.md#sources). The fee pays for supplying the drug and is no part of its price, so only the rest is reduced: (rate − $0.270) ÷ 1.06 × 0.72 + $0.270. The final rule's rates, in use until CMS's first quarterly ones are loaded, are October 2026's price limits and hold that year's fee, $0.265 (S3, section V.B.4), which is then the one taken out and added back. The rule does not say outright that the fee is left whole; that is Breaking B's reading ([decision 0053](../adr/0053-opps-2027.md#decision-outcome)).

- **Alaska and Hawaii** (section X.C): the hospital's cost-of-living factor, from the impact file, multiplies the 40 percent of the rate the wage index leaves alone, or the whole rate of a drug, blood product, brachytherapy source or skin substitute. A hospital there that the impact file leaves out has no estimate. An estimate by area leaves the factor out and says so.
- **The 340B remedy offset** rises from about 0.5 to 2 percent for the hospitals in addendum R (step 6 of [Payment](#payment)).
- **Services taken off the inpatient-only list:** each is priced by its new status indicator from January 1, 2027.
- **Software as a medical service** (section X.B): SI O1, paid in New Technology APCs.
- **Imaging without contrast at excepted off-campus departments** (section X.A): 40 percent of the rate, [with modifier PO](#off-campus-departments-and-older-imaging-equipment).

**Until CMS posts January's addenda,** the final rule's own rates price January 1 to March 31, 2027, labeled `opps_final_rule_rates`. January's drug rates will differ, since CMS updates them each quarter.

## How Breaking B prices it

- **When:** a line whose setting is **Hospital outpatient** (`outpatientHospital`, places of service 19 and 22), for a code Addendum B lists on its date with an SI other than A or Y. The physician fee schedule then takes the facility rate. What another fee schedule pays for a code with SI A, such as therapy, a laboratory test or a brace, is the hospital's too (S2, 10.1 and 10.1.1), and nothing entered about the clinician changes it. Of a test with a technical and a professional component, the hospital is paid the technical one and the clinician the professional one ([hospital patients](physician-fee-schedule.md#hospital-patients)); drugs, imaging drugs and supplies are only the hospital's, paid or packaged ([42 CFR 410.42(a)](https://www.ecfr.gov/current/title-42/section-410.42)); equipment that is not implanted (Y) is a supplier's, billed to a Durable Medical Equipment Medicare Administrative Contractor (DME MAC) (Addendum D1). The setting is offered for such codes, also those no physician rate distinguishes, such as a clinic visit or a drug. With no Addendum B loaded, whether the OPPS pays a hospital outpatient line or packages it is unknown, so no other fee schedule takes it, and the line has no estimate (`no_data_for_date`) until an Admin loads one.
- **Hospital:** the CCN (`location.ccn`), which sets the wage index with the hospital's reclassifications, its 340B and rural status, and its quality reporting (PS-06). The worksheet, and `POST /api/v1/hospitals/search`, find a hospital by name, CCN or NPI in the impact file for the year of service, or in the Provider Specific File by the name S10 gives it; one S10 does not name is found by CCN or NPI only. The impact file leaves out children's and cancer hospitals, which the OPPS holds harmless (section 1833(t)(7)(D)(ii) of the Social Security Act), and hospitals without claims in its base year (the layout in S4's facility-specific impacts, read 2026-12-12). A CCN neither file lists is invalid.
- **A hospital the impact file leaves out** is priced from its Provider Specific File record as the Pricer prices it (S8, `Opps2026RulePricer`; [decision 0044](../adr/0044-hospitals-outside-the-impact-file.md)), labeled `psf_wage_index`, when the record is in effect, not waived, and of a hospital provider type (S2, 50.1: 00 or blank, 02 to 05, 07, 13 to 17, 21 or 22); another provider type is not implemented. Its wage index, each step in the trace:
  1. Special payment indicator 1 or 2 in a record from the year of service: the record's special wage index, as it is. With a record from an earlier year, the one in CMS's list for the year, if it names the hospital.
  2. Blank: table 3's wage index for the record's actual CBSA and state, raised to the greater of the state's rural floor and imputed floor.
  3. With neither a wage index nor a payment CBSA in the record: plus the county's out-migration adjustment (table 4A).
  4. With supplemental flag `1` in a record from the year of service: a decrease of more than 5 percent from the supplemental (prior year's) wage index, the change rounded to four places, is capped at 95 percent of it, rounded to four places. With a record from an earlier year, the prior year's index comes from CMS's list for the year; a hospital it leaves out has no cap ([decision 0090](../adr/0090-yearly-wage-index-lists.md)).

  Indicators Y and D, a hospital reclassified to another area, are not implemented: table 3's reclassified wage index for rural areas differs from the Pricer's. At such a hospital, or one whose wage index cannot be worked out, where the Pricer returns the claim, only lines without a wage adjustment, such as status indicators R, U and S1, are priced, as drugs are at any hospital. Those lines do not need the inpatient wage index tables either, so they are priced while the tables for the year are not loaded; a line paid through another line's APC is checked against that APC's status indicator ([decision 0045](../adr/0045-one-click-data-and-grounded-gaps.md)). A sole community or essential access community hospital (types 16, 17, 21 and 22) is rural when its actual, wage index or payment CBSA is a state's rural area. For a children's (05) or cancer (13) hospital, any estimate is labeled `cost_report_payments`: the hold-harmless transitional outpatient payments (S2, 70) and a cancer hospital's payment adjustment (S2, 10.6.3) are settled through the cost report and left out.

- **Without a CCN:** with a CBSA, a labeled estimate from the area's wage index before reclassification (the ASC wage index), without the hospital's own adjustments, which are reported as skipped (PS-06). Without a CBSA, the one the ZIP code lies in, labeled `cbsa_from_zip`: the Census Bureau's ZIP Code Tabulation Area of the same digits, placed by CMS's county to CBSA crosswalk for the year, when all its counties are in one CBSA ([decision 0041](../adr/0041-zip-code-areas.md)). Without either, the line asks for the CCN. An 837I line waits for its CCN in review instead (EDI-02). Status indicators R, U and S1, paid without a wage adjustment, get the national rate either way, labeled `hospital_not_known`, without the hospital's own adjustments.
- **One step for two programs:** CMS's I/OCE decides what is packaged, discounted and paid in full, and its OPPS Pricer then prices the result. Breaking B does both for a claim and shows each decision. It does not do the rest of the I/OCE's work: edits on diagnoses, revenue codes, bill types, patient age and sex, or missing device codes.
- **Claims:** a request is one claim per hospital. A line that cannot be evaluated, such as one with a modifier the code set does not list, withholds every line whose payment depends on the claim, and the rest of the claim is priced (EDI-07). So does a line the plan cannot rate: a Level I code while CPT content is off, a code no file lists, or a service packaging decides by that has a payment-changing modifier or no rate. It could be a comprehensive service or an inpatient-only procedure, so every service on the claim is withheld, Q4, A and Y services included, apart from the comprehensive exclusions on dates other than its own and those of any inpatient-only procedure, unless the line carries modifier CA, which makes one payment for the whole claim, and items the OPPS never pays separately. An inpatient-only procedure that cannot be evaluated leaves nothing unpaid: every service it could leave unpaid, on any date, since its corrected modifiers could include CA, is withheld instead (MOD-03). A claim whose dates fall in two Addendum B quarters is not planned, apart from the services packaging leaves alone on dates without an inpatient-only procedure. Exclusions the rule describes only by kind, such as services on another claim, are reported as partly checked.
- **Drugs and laboratory tests:** a line the OPPS pays gets the OPPS estimate alone, not a Part B drug or laboratory estimate as well.
- **Modifiers:** PO, PN, ER, CT, FX and FY are read as [above](#off-campus-departments-and-older-imaging-equipment). JG, TB and ND are read [from 2027](#changes-in-2027); before that, and for other Level II modifiers, the estimate says they are only partly checked. JW and JZ are checked on a drug with status indicator G or K as for [Part B drugs](part-b-drugs.md#units-and-discarded-drugs), and need no check on a packaged one (N). PT changes the [cost sharing](#cost-sharing). Level I modifiers apply as [multiple procedures](#multiple-procedures) describes.
- **Coding edits:** the National Correct Coding Initiative (NCCI) tables for hospitals are applied to the claim first, and a line they deny is left out of packaging and the discount ([coding edits](coding-edits.md#how-breaking-b-applies-them)).
- **Not applied, and said so on the estimate:** outliers, payment for S1 at rural sole community hospitals, and a hospital's elected lower copayment.
- **Channels:** the worksheet, the Representational State Transfer (REST) application programming interface (API), the Model Context Protocol (MCP) server, and 837I outpatient files ([bulk pricing](../bulk-and-edi.md#837i-files)). Hospital search is not an MCP tool.

## Validation

Synthetic engine tests cover each rule with made-up rates and CMS's worked examples (`OppsTests`, `Opps2027Tests`), and each step of the wage index worked out for a hospital the impact file leaves out, with values worked by hand from the Pricer's rules. The shares for off-campus departments and older equipment have made-up rates too (`OppsModifierTests`). The local licensed tier (`OppsLicensedTests`) prices every row of the October 2026 Addendum B that the OPPS pays on its own, except J1 rows, at a made-up hospital whose wage index is 1, and on 2026-12-12 all 3,929 matched the published rate, drugs to the tenth of a cent. It does the same for the 2027 final rule's Addendum B, whose rows all matched on 2026-12-18, and prices each of its drugs with modifier JG: on 2027-01-02, 40 kept their rate as paid at hospitals' average cost, the count made separately from CMS's files. That checks loading and the rate steps, not the wage adjustment or packaging, since the expected amount comes from the file Breaking B reads.

**Against CMS's own programs (PS-07):** `OppsProgramLicensedTests`, in the licensed tier, prices 363 made-up claims of October 2026, 1,096 lines in all, of Level II codes, and compares each line with what CMS's I/OCE V27.3 and then its OPPS Pricer 2026.2 (v2.16.0) returned for it on 2027-01-01: whether it is packaged, what Medicare allows, the deductible and the coinsurance. All agree to the cent. The claims mix comprehensive, conditionally packaged and preventive services and procedures discontinued before anesthesia, at five hospitals, with and without a deductible due; drug amounts, which the Pricer does not price, are not compared. Not covered: 2027, for which CMS has published no Pricer yet, the off-campus and imaging modifiers, outliers, and hospitals the impact file leaves out.

## Open questions

Tracked in [open items](../open-items.md): Connecticut ZIP codes for the area fallback, observation visits billed with Level I codes, modifier CA, the order in which the deductible reaches a hospital's drugs, S1 at rural sole community hospitals, an MCP hospital search, and an official reference for the wage index worked out from the Provider Specific File.

## Related

- [Ambulatory surgical center payment system](asc.md)
- [Bulk pricing and EDI](../bulk-and-edi.md)
- [Clinical laboratory fee schedule](clinical-lab.md)
- [Part B drugs](part-b-drugs.md)
- [Rule coverage](../reference/rule-coverage.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
