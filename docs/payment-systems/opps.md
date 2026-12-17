# Hospital outpatient prospective payment system (PS-OPPS)

How Medicare Part B pays hospitals for outpatient services under the Outpatient Prospective Payment System (OPPS), and how Breaking B prices it. The hospital's payment is separate from the physician's: a hospital outpatient line gets both estimates, side by side, never added ([PS-04](../../specs/02-application/spec.md#4-payment-systems), [decision 0039](../adr/0039-opps-pricing.md)).

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Status indicators](#status-indicators)
- [Payment](#payment)
- [Packaging](#packaging)
- [Multiple procedures](#multiple-procedures)
- [Cost sharing](#cost-sharing)
- [Changes in 2027](#changes-in-2027)
- [How Breaking B prices it](#how-breaking-b-prices-it)
- [Validation](#validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-12.

| Ref | Source |
| --- | --- |
| S1 | [OPPS quarterly addenda](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates) |
| S2 | [Medicare Claims Processing Manual, chapter 4](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c04.pdf) |
| S3 | [Calendar year (CY) 2026 OPPS and ambulatory surgical center (ASC) final rule, 90 Federal Register (FR) 53448](https://www.federalregister.gov/documents/2025/11/25/2025-20907/medicare-program-hospital-outpatient-prospective-payment-and-ambulatory-surgical-center-payment) |
| S4 | [CMS-1834-FC, the CY 2026 final rule's addenda and facility-specific impacts](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices/cms-1834-fc), and [CMS-1850-FC for 2027](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices/cms-1850-fc) |
| S5 | [Provider Specific Data for Public Use in Parquet format](https://www.cms.gov/medicare/payment/prospective-payment-systems/provider-specific-data-public-use-parquet-format) |
| S6 | [Medicare Learning Network (MLN) article MM14683: deductible, coinsurance and premium rates for 2027](https://www.cms.gov/files/document/mm14683-medicare-deductible-coinsurance-premium-rates-cy-2027-update.pdf) |
| S7 | [2027 OPPS and ASC final rule fact sheet](https://www.cms.gov/newsroom/fact-sheets/calendar-year-2027-hospital-outpatient-prospective-payment-system-opps-ambulatory-surgical-center-0) |
| S8 | [CMS Pricer source code and software](https://www.cms.gov/pricersourcecodesoftware): OPPS Pricer 2026.2 v2.16.0, Java source code, read for its rules only ([testing](../specification/testing.md#cms-pricer-programs)) |
| S9 | Inpatient prospective payment system (IPPS) final rule pages for [fiscal year (FY) 2026](https://www.cms.gov/medicare/payment/prospective-payment-systems/acute-inpatient-pps/fy-2026-ipps-final-rule-home-page) and [FY 2027](https://www.cms.gov/medicare/payment/prospective-payment-systems/acute-inpatient-pps/fy-2027-ipps-final-rule-home-page): tables 3 (wage index by CBSA) and 4A (out-migration adjustment by county), read 2026-12-13 |
| S10 | [Hospital Enrollments](https://data.cms.gov/provider-characteristics/hospitals-and-other-facilities/hospital-enrollments) on `data.cms.gov`, monthly, through the site's catalog ([decision 0043](../adr/0043-catalog-discovery.md)), read 2026-12-13 |

## Release files

| Dataset | File | What Breaking B reads |
| --- | --- | --- |
| `opps` | Addendum B (S1), quarterly | Each code's status indicator (SI), Ambulatory Payment Classification (APC), payment rate, national and minimum unadjusted copayment, and the adjusted copayment. A copayment of `.` means the minimum, 20 percent of the rate, applies. Most rows are Level I, so a release without an accepted license drops them (CPT-09) |
| `opps-apc` | Addendum A (S1), quarterly | Each APC's title, SI, rate and copayments: the rates composite and comprehensive payments use. A New Technology APC is one whose title starts so |
| `opps-rule` | The final rule's addenda (S4), yearly | Addendum J's rank for choosing a claim's primary comprehensive service and its complexity adjustments, addendum M's composite assignments, and addendum R's hospitals subject to the 340B remedy offset |
| `opps-hospitals` | The facility-specific impact file (S4), yearly | Every hospital by CMS Certification Number (CCN): name, core-based statistical area (CBSA), wage index after reclassification, CMS's cap and transition, and whether it is a rural sole community or essential access community hospital |
| `asc-wage-index` | The ASC wage index archive, yearly ([ASC](asc.md#release-files)) | Without a hospital: each area's wage index before reclassification, and each county's CBSA |
| `zcta-county` | The Census Bureau's 2020 ZCTA to county relationship file ([decision 0041](../adr/0041-zip-code-areas.md)) | Without a hospital or a CBSA: the counties of each ZIP Code Tabulation Area (ZCTA) |
| `opsf` | The outpatient Provider Specific File (S5), about quarterly, in Parquet, from July 2025; each archive covers its month onward. January 2026's holds no outpatient file, so October 2025's covers those dates | Each provider's latest record: CCN, National Provider Identifier (NPI), effective and termination dates, provider type, the hospital quality indicator (`1` met or not required, blank not met), and what the wage index of a hospital the impact file leaves out is worked out from: the waiver and special payment indicators, the actual, wage index and payment CBSAs, the special wage index, the state and county codes, and the supplemental wage index and its flag, as S2 section 50.1 defines them. The CCN is kept as CMS writes it, 6 to 11 characters, though section 50.1 gives it 6 |
| `ipps-wage-index` | Tables 3 and 4A of each IPPS final rule (S9), yearly | For a hospital the impact file leaves out: each CBSA's wage index and reclassified wage index in each state, each state's rural floor (its rural row) and imputed floor, and each county's out-migration adjustment. FY 2026's tables are the OPPS's for calendar year 2026 (S3, section II.C) |
| `hospital-enrollments` | CMS's Hospital Enrollments (S10), monthly | The name of each enrolled hospital by CCN, for search and the estimate |

A new year's final rule page is added as a landing page by an edit (ING-17). Dataset details are in the [dataset inventory](../reference/dataset-inventory.md).

## Status indicators

From Addendum D1 and S2, 10.4 and 10.4.1:

| SI | Meaning | Breaking B |
| --- | --- | --- |
| G, J1, J2, K, Q1, Q2, Q3, R, S, S1, T, U, V | Paid by APC, alone or as the claim decides | Priced |
| N | Packaged | Known $0: no separate payment |
| Q4 | Laboratory test, packaged when the claim has a J1, J2, S, T, V, Q1, Q2 or Q3 service | Known $0 on such a claim; otherwise priced under the [clinical laboratory fee schedule](clinical-lab.md) |
| D, E1, E2 | Discontinued, or not paid by Medicare | Known $0: Medicare does not pay |
| B, C, M | Another code for this bill type, inpatient only, or not billable to the contractor | Unavailable: not paid under the OPPS. The claim's other services on the date of a C procedure are not paid either ([Packaging](#packaging)) |
| F, H, H1, L | Paid at reasonable cost or by charge | Unavailable: a rate can be supplied |
| K1, P | Rules this release does not apply | Unavailable: not implemented |
| A, Y | Paid under another fee schedule | No OPPS estimate |

## Payment

For each separately paid line (S2, 10.1.1 to 10.8; S3, sections II.E, II.H and XIV.E):

1. **National rate:** Addendum B's rate for the code, or Addendum A's for the APC the claim assigns.
2. **Quality reporting:** a hospital whose quality indicator is blank did not meet the reporting requirements, and its rate is multiplied by the reporting ratio, 0.9805 for 2026, and rounded. This applies to SIs J1, J2, P, Q1, Q2, Q3, R, S, T, U and V, and not to New Technology APCs.
3. **Rural sole community hospitals:** 7.1 percent more, rounded to the cent before the wage adjustment, as the OPPS Pricer computes it (S8), except SIs F, G, H, H1, K, K1 and U (S2, 10.6.1; S3, section II.E) and S1, which the Pricer leaves out (S8).
4. **Wage adjustment:** 60 percent of the rate is labor-related and multiplied by the hospital's wage index: `rate × 0.6 × wage index + rate × 0.4`, for SIs J1, J2, P, Q1, Q2, Q3, S, T and V. CMS's example: APC 5071 at $723.47 and a wage index of 1.3697 gives $883.95, or $866.71 at the reduced rate of $709.36 (S3, section II.H).
5. **340B remedy offset:** for a hospital addendum R lists, the rate of SIs J1, J2, P, Q1, Q2, Q3, R, S, S1, T, U and V is multiplied by 0.9951 for 2026 (Addendum B notes), after the wage adjustment, as the Pricer applies it (S8). New Technology APCs keep their fixed rates (S3, 90 FR 53721; S8). The rate for one unit is then rounded to the cent.
6. **Units:** the rate times the units, rounded to the cent. The Pricer instead multiplies the unrounded rate by the units and the multiple procedure discount, rounds once, and applies the 340B offset to that payment, rounding again, so a line with several units, a discount or the offset can differ by a cent ([open item 82](../open-items.md)).

Separately paid drugs and biologicals (G, K) are paid at the national rate, not wage adjusted. Outlier payments need the hospital's charges and cost-to-charge ratio, so they are flagged, not calculated (PS-06).

## Packaging

The claim decides which lines are paid. Breaking B looks at every line the request gives for the same hospital, each with its own date, in this order; first, though, a claim with an inpatient-only procedure (SI C) follows S2, 180.7: the other services on its date are not paid, a known $0, including a laboratory test or other service another fee schedule would pay on another date, and the rest of the claim is planned without them. Two exceptions pay them: the patient died before admission (modifier CA), and a C procedure that is a separate procedure on a claim with a T service that date or a J1 service, which the Integrated Outpatient Code Editor documentation lists. Breaking B does not load that list, so a claim where either could apply is not priced. A comprehensive APC packages adjunctive services, laboratory tests and durable medical equipment among them (S3, section II.A.2.b); which services with SI A or Y it packages is not in the files Breaking B reads, so those services on a claim with a J1 service are withheld (S2, 10.2.1, 10.2.3, 10.4 and 10.4.1; S3, sections II.A.2.b and II.A.2.c; S4, addenda J and M):

1. **Comprehensive APC (J1):** the J1 service ranked first by addendum J is paid once at its APC, raised to another APC where a pair of its codes, or two units of one, has a complexity adjustment. The other lines are packaged, except F, G, H, H1, K1, L and U, unclassified drugs, and New Technology APCs.
2. **Observation (APC 8011, J2):** without a T service on the claim, 8 or more hours of observation with a qualifying visit on the same day or the day before is paid as APC 8011; the visit and observation lines are packaged into it. A direct referral for observation (G0379) is paid only with observation (G0378) on its date and no service with status indicator T or V or critical care (APC 5041) that day; otherwise it is packaged, as status indicator N (S2, 290.5.2).
3. **Composites (Q3):** imaging of one family on one date, more than one unit in all, is paid once at the family's APC (8004, 8005 to 8006 or 8007 to 8008), with contrast where any line has it. Partial hospitalization and mental health services on one date are paid at APC 8010 when their total exceeds APC 5864's rate.
4. **Conditional packaging:** Q1 lines are packaged on a claim with an S, T or V service, Q2 lines on one with a T service, and both when a composite is paid. Of the Q1 and Q2 lines left, only the highest paid is separate.

A packaged line shows a known $0 with the reason, never a missing amount (RES-04). Critical care with trauma (APCs 5041 and 5045) needs information claims carry beyond codes, so on a claim where it falls on the date of a service addendum M packages into it, every service the claim's packaging and multiple procedure discount decide is withheld; drugs and other services the claim cannot change are priced.

## Multiple procedures

S2 (10.5) discounts multiple surgical procedures furnished during the same operative session: the one with the highest weight is paid in full, every other at 50 percent. A claim does not show the session, so Breaking B takes T services on the same date for the same hospital to be one session and ranks them by national rate. The Integrated Outpatient Code Editor, which assigns each line its discount, is published behind a license page and was not read; this grouping is open item 93. Units count as procedures: the highest line is paid (1 + 0.5 × (units − 1)) / units of its rate, truncated to eight decimal places, and every other line 50 percent, as CMS's OPPS Pricer applies the discounting formulas the Integrated Outpatient Code Editor assigns (S8, `CalculateDiscountRate`, formulas 2 and 5). Procedures discontinued before anesthesia are identified by Level I modifiers, so those lines are unpriced ([decision 0021](../adr/0021-payment-modifiers.md)).

## Cost sharing

From S2, 30.2, and S3, section II.I:

- **Coinsurance:** the copayment's share of the rate: the adjusted copayment where Addendum B lists one below the national copayment and not equal to the cap, which Addendum B lists in that column for a copayment it caps (a drug whose coinsurance the Inflation Reduction Act lowers), otherwise the national copayment. Where only the minimum is listed, 20 percent.
- **Deductible:** subtracted from the adjusted rate first. CMS's example: a $300 adjusted rate at 70 percent with a $100 unmet deductible gives $140 from Medicare and $160 from the patient; met, $210 and $90.
- **Cap:** the copayment for a procedure or service is at most that year's inpatient hospital deductible (S2, 30.2). CMS's OPPS Pricer caps a line at that deductible times its units times its multiple procedure discount rate (S8, `AdjustMaximumNationalReducedCoinsurance`), drug lines included; a composite is one service. The patient's share of a fraction of a unit is not estimated. The deductible is $1,736 for 2026 (Addendum B) and $1,776 for 2027 (S6). Medicare pays the rest. CMS's example: a $2,000 rate at 55 percent and a $776 cap give $1,124 from Medicare and $876 from the patient.
- A line paid at a composite or comprehensive APC takes Addendum A's copayment for that APC.

## Changes in 2027

From S7, the 2027 rule pays 340B-acquired drugs at average sales price minus 28 percent, pays imaging without contrast at excepted off-campus departments at a rate equivalent to the physician fee schedule, adds a cost-of-living adjustment for Alaska and Hawaii, and cuts the conversion factor for non-drug services by 2 percent for hospitals enrolled before 2018. Each needs facts a request does not carry yet, so a 2027 line is unavailable with _not implemented in this release_ until those inputs are defined.

## How Breaking B prices it

- **When:** a line whose setting is **Hospital outpatient department** (`outpatientHospital`, places of service 19 and 22), for a code Addendum B lists on its date with an SI other than A or Y. The physician fee schedule then takes the facility rate. The setting is offered for such codes, also those no physician rate distinguishes, such as a clinic visit or a drug.
- **Hospital:** the CCN (`location.ccn`), which sets the wage index with the hospital's reclassifications, its 340B and rural status, and its quality reporting (PS-06). The worksheet, and `POST /api/v1/hospitals/search`, find a hospital by name, CCN or NPI in the impact file for the year of service, or in the Provider Specific File by the name S10 gives it. The impact file leaves out children's and cancer hospitals, which the OPPS holds harmless (section 1833(t)(7)(D)(ii) of the Social Security Act), and hospitals without claims in its base year (the layout in S4's facility-specific impacts, read 2026-12-12). A CCN neither file lists is invalid.
- **A hospital the impact file leaves out** is priced from its Provider Specific File record as the Pricer prices it (S8, `Opps2026RulePricer`; [decision 0044](../adr/0044-hospitals-outside-the-impact-file.md)), labeled `psf_wage_index`, when the record is in effect, not waived, and of a hospital provider type (S2, 50.1: 00 or blank, 02 to 05, 07, 13 to 17, 21 or 22); another provider type is not implemented. Its wage index, each step in the trace:
  1. Special payment indicator 1 or 2: the record's special wage index, as it is, when the record is from the year of service.
  2. Blank: table 3's wage index for the record's actual CBSA and state, raised to the greater of the state's rural floor and imputed floor.
  3. With neither a wage index nor a payment CBSA in the record: plus the county's out-migration adjustment (table 4A).
  4. With supplemental flag `1`: a decrease of more than 5 percent from the supplemental wage index, the change rounded to four places, is capped at 95 percent of it, rounded to four places.

  Indicators Y and D, a hospital reclassified to another area, are not implemented: table 3's reclassified wage index for rural areas differs from the Pricer's. At such a hospital, or one whose wage index cannot be worked out, where the Pricer returns the claim, only lines without a wage adjustment, such as status indicators R, U and S1, are priced, as drugs are at any hospital. Those lines do not need the inpatient wage index tables either, so they are priced while the tables for the year are not loaded; a line paid through another line's APC is checked against that APC's status indicator ([decision 0045](../adr/0045-one-click-data-and-grounded-gaps.md)). A sole community or essential access community hospital (types 16, 17, 21 and 22) is rural when its actual, wage index or payment CBSA is a state's rural area. For a children's (05) or cancer (13) hospital, any estimate is labeled `cost_report_payments`: the hold-harmless transitional outpatient payments (S2, 70) and a cancer hospital's payment adjustment (S2, 10.6.3) are settled through the cost report and left out.

- **Without a CCN:** with a CBSA, a labeled estimate from the area's wage index before reclassification (the ASC wage index), without the hospital's own adjustments, which are reported as skipped (PS-06). Without a CBSA, the one the ZIP code lies in, labeled `cbsa_from_zip`: the Census Bureau's ZIP Code Tabulation Area of the same digits, placed by CMS's county to CBSA crosswalk for the year, when all its counties are in one CBSA ([decision 0041](../adr/0041-zip-code-areas.md)). Without either, the line asks for the CCN. An 837I line waits for its CCN in review instead (EDI-02). Status indicators R, U and S1, paid without a wage adjustment, get the national rate either way, labeled `hospital_not_known`, without the hospital's own adjustments.
- **Claims:** a request is one claim per hospital. A line that cannot be evaluated, such as one with a modifier the code set does not list, withholds every line whose payment depends on the claim, and the rest of the claim is priced (EDI-07). So does a line the plan cannot rate: a Level I code while CPT content is off, a code no file lists, or a service packaging decides by that has a payment-changing modifier or no rate. It could be a comprehensive service or an inpatient-only procedure, so every service on the claim is withheld, Q4, A and Y services included, apart from the comprehensive exclusions on dates other than its own and those of any inpatient-only procedure, unless the line carries modifier CA, which makes one payment for the whole claim, and items the OPPS never pays separately. An inpatient-only procedure that cannot be evaluated leaves nothing unpaid: every service it could leave unpaid, on any date, since its corrected modifiers could include CA, is withheld instead (MOD-03). A claim whose dates fall in two Addendum B quarters is not planned, apart from the services packaging leaves alone on dates without an inpatient-only procedure. Exclusions the rule describes only by kind, such as services on another claim, are reported as partly checked.
- **Drugs and laboratory tests:** a line the OPPS pays gets the OPPS estimate alone, not a Part B drug or laboratory estimate as well.
- **Modifiers:** modifiers that change what a line is paid (S2, 20.6.9 to 20.6.15) are not applied, so those lines are unpriced: the device credits FB and FC, the off-campus department modifiers PO and PN, and the imaging modifiers CT, FX and FY. Other Level II modifiers, such as JG and TB, are reported as partly checked. Level I modifiers follow [decision 0021](../adr/0021-payment-modifiers.md).
- **Not applied, and said so on the estimate:** outliers, National Correct Coding Initiative (NCCI) edits for hospital outpatient claims (S2, 20.6), payment for S1 at rural sole community hospitals, and a hospital's elected lower copayment.
- **Channels:** the worksheet, the Representational State Transfer (REST) application programming interface (API), the Model Context Protocol (MCP) server, and 837I outpatient files ([bulk pricing](../bulk-and-edi.md#837i-files)). Hospital search is not an MCP tool.

## Validation

Synthetic engine tests cover each rule with made-up rates and CMS's worked examples (`OppsTests`), and each step of the wage index worked out for a hospital the impact file leaves out, with values worked by hand from the Pricer's rules. The local licensed tier (`OppsLicensedTests`) prices every row of the October 2026 Addendum B that the OPPS pays on its own, except J1 rows, at a made-up hospital whose wage index is 1, and on 2026-12-12 all 3,929 matched the published rate, drugs to the tenth of a cent. That checks loading and the rate steps, not the wage adjustment or packaging, since the expected amount comes from the file Breaking B reads. No comparison with an independent official reference has been run: CMS's OPPS Pricer was evaluated and its rules are cited, but its outputs are not compared ([open item 77](../open-items.md#decisions)), so OPPS accuracy is not verified (PS-07).

## Open questions

Tracked in [open items](../open-items.md): how the multiple procedure discount groups lines, Connecticut ZIP codes for the area fallback, the 2027 method changes, observation visits billed with Level I codes, critical care with trauma, S1 at rural sole community hospitals, an MCP hospital search, and an official reference to validate against, for the wage index worked out from the Provider Specific File too.

## Related

- [Ambulatory surgical center payment system](asc.md)
- [Bulk pricing and EDI](../bulk-and-edi.md)
- [Clinical laboratory fee schedule](clinical-lab.md)
- [Part B drugs](part-b-drugs.md)
- [Rule coverage](../reference/rule-coverage.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
