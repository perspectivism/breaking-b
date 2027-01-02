# Ambulatory surgical center payment system (PS-ASC)

How Medicare Part B pays ambulatory surgical centers (ASCs) for their facility services, and how Breaking B prices it. The ASC's payment is separate from the physician's: an ASC line gets both estimates, each on its own claim with its own total, never added ([PS-04](../../specs/02-application/spec.md#4-payment-systems), [decision 0038](../adr/0038-asc-pricing.md)).

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Payment indicators](#payment-indicators)
- [Payment](#payment)
- [Multiple and terminated procedures](#multiple-and-terminated-procedures)
- [Device credits](#device-credits)
- [Pass-through devices](#pass-through-devices)
- [Cost sharing](#cost-sharing)
- [How Breaking B prices it](#how-breaking-b-prices-it)
- [Validation](#validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-12; S2 read again in full, and S10 to S14, 2026-12-18.

| Ref | Source |
| --- | --- |
| S1 | [ASC payment rates and addenda](https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-payment-rates-addenda) |
| S2 | [Medicare Claims Processing Manual, chapter 14](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c14.pdf) |
| S3 | [Medicare Claims Processing Manual, chapter 18](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c18.pdf) |
| S4 | [42 Code of Federal Regulations (CFR) 416.172, Adjustments to national payment rates](https://www.ecfr.gov/current/title-42/section-416.172) |
| S5 | [42 CFR 416.171, Determination of payment rates for ASC services](https://www.ecfr.gov/current/title-42/section-416.171) |
| S6 | [Calendar year (CY) 2026 hospital outpatient prospective payment system (OPPS) and ASC final rule, 90 Federal Register (FR) 53448](https://www.federalregister.gov/documents/2025/11/25/2025-20907/medicare-program-hospital-outpatient-prospective-payment-and-ambulatory-surgical-center-payment) |
| S7 | [CY 2026 final rule page](https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-regulations-and-notices/cms-1834-fc) and [CY 2027 final rule page](https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-regulations-and-notices/cms-1850-fc) |
| S8 | [First Coast ASC fee schedule, Florida, October 2026](https://medicare.fcso.com/data/fees/2026/asc-fl-oct-2026.xlsx) |
| S9 | [CY 2027 OPPS/ASC final rule, FR Doc. 2026-22739](https://www.federalregister.gov/documents/2026/11/06/2026-22739/medicare-program-hospital-outpatient-prospective-payment-and-ambulatory-surgical-center-payment) |
| S10 | [NCCI Policy Manual for Medicare, 2027](https://www.cms.gov/files/document/medicare-ncci-2027-full-policy-manual.pdf), introduction and chapter III |
| S11 | [How to Use NCCI Tools](https://www.cms.gov/outreach-and-education/medicare-learning-network-mln/mlnproducts/downloads/how-to-use-ncci-tools.pdf) |
| S12 | [ASC code pairs](https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc-payment/asc-code-pairs) |
| S13 | [42 CFR 410.152, Amounts of payment](https://www.ecfr.gov/current/title-42/section-410.152), (l)(5) |
| S14 | [SE1422, Medically Unlikely Edits and Bilateral Surgical Procedures](https://www.cms.gov/files/document/se1422-medically-unlikely-edits-mue-and-bilateral-surgical-procedures2025.pdf) |

## Release files

- **Addenda (S1), quarterly.** A ZIP archive with a workbook and accessible comma-separated copies: addendum AA lists covered surgical procedures (code, CMS's asterisk marks, short descriptor, whether the multiple procedure discount applies, payment indicator, weight, national unadjusted rate), BB covered ancillary services (with a pass-through expiry and, for some drugs, an adjusted copayment), DD1 the payment indicators, FF the device's part of each procedure's rate, and EE and DD2 excluded codes and comments. The asterisk column has no name; Breaking B reads it as the column after the code. Most rows are Level I, so a release without an accepted license drops them (CPT-09). October 2026 is a direct link; older quarters go through CMS's license page. Breaking B reads releases from 2026.
- **Final rule rates (S7), yearly** (`asc-rule`). From 2027, each final rule's page links addenda AA, BB and FF through CMS's license page. They price January to March until that quarter's addenda are loaded, and every such estimate says so (`asc_final_rule_rates`, [decision 0054](../adr/0054-asc-2027.md)). A new year's rule page is added as a landing page by an edit (ING-17).
- **Wage index (S7), yearly.** Each year's final rule page links a ZIP archive with the pre-reclassification wage index by core-based statistical area (CBSA), and a two-digit code for each state's rural areas: CBSA, name and the year's index. The 2027 archive holds ZIP files inside it, each with the same table twice; Breaking B reads a table inside a nested archive, and identical copies once. A new year's rule page is added as a landing page by an edit (ING-17). The county to CBSA crosswalk beside it gives each county's final CBSA for the year, with CMS's mark for a capped index or a transition CBSA, so a ZIP code can be placed in a CBSA ([decision 0041](../adr/0041-zip-code-areas.md)).
- **Code pairs (S12), from January, with additions in later quarters** (`asc-code-pairs`). Each row has a device, a procedure, the share of the procedure's payment removed and the first and last dates of service. January's file has the year's pairs; a later quarter's has only the pairs it adds, and CMS posts none for a quarter without any, so a year's files are used together, once all are loaded. All go through CMS's license page. Breaking B reads them from 2026; on 2026-12-18 CMS listed none for 2027.

## Payment indicators

From addendum DD1 (S1):

| Indicators | Meaning | Breaking B |
| --- | --- | --- |
| A2, D2, G2, J8, P2, P3, R2, Z2, Z3 | Surgical procedures (J8 device-intensive), and radiology and diagnostic services | Wage adjusted |
| H2, K2, S2 | Brachytherapy sources, separately paid drugs and biologicals, skin substitutes | National rate, not wage adjusted (S4 (c)(2); S2, 40.2; S6 at 90 FR 53843; S9 at 91 FR 70652 to 70653 keeps them at outpatient rates for 2027) |
| F4, J7, K7 | Corneal tissue and hepatitis B vaccine, pass-through devices, unclassified drugs | Contractor priced: unpriced |
| D1, L1, N1 | Packaged | No separate payment: Medicare pays $0 |
| B5, D5, K5 | Alternative code, deleted code, no pricing information | No payment: $0 |
| L6 | New technology intraocular lens or non-opioid device | Not priced in this version |

Codes marked `***`, non-opioid alternatives, are paid at most 18 percent of the outpatient amount of the service they go with (addendum BB, note 4), which needs outpatient data, so they are not priced. A code on neither list is not paid to an ASC, and gets no ASC estimate.

## Payment

1. The national unadjusted rate (S1), or the lower one of a center that missed [quality reporting](#quality-reporting).
2. For a wage-adjusted indicator, half is labor-related and multiplied by the area's wage index: `rate x 0.5 x wage index + rate x 0.5`, rounded to the cent (S2, 30 and 40.2; S4 (c)). A place outside every CBSA takes its state's rural index (S2, 40.2). The device portion of a J8 procedure is adjusted too: First Coast's amounts (S8) match the full formula.
3. That rate times the units.
4. The cut beside a pass-through device ([below](#pass-through-devices)).
5. The lesser of the line's charge and that amount (S2, 30 and 40).
6. The multiple procedure discount, last ([below](#multiple-and-terminated-procedures)).

Medicare then pays 80 percent after the deductible, and the patient 20 percent (S2, 30).

### Quality reporting

An ASC that missed CMS's quality reporting requirements for the year is paid less (S5 (a)(2)). The addenda list only the full rates; the final rules give the conversion factor behind each:

| Year | Requirements met | Requirements missed | Source           |
| ---- | ---------------- | ------------------- | ---------------- |
| 2026 | $56.322          | $55.224             | S6, section XIII |
| 2027 | $57.721          | $56.592             | S9, section XIII |

- **Which rates fall:** those worked out from the factor, with indicators A2, D2, G2, P2, R2 and Z2, and the service part of J8 (S9). The lower rate is the listed one ÷ the full factor × the lower factor, rounded to the cent; for J8 the device's part (addendum FF) is left out first and added back.
- **How it is said:** no CMS file read names these centers, so the worksheet has a box, **This center missed Medicare's quality reporting**, and the API and MCP take `settings.ascQualityReporting`. Ticked, the estimate says that it uses the lower rate (`asc_quality_missed`). Not said, it assumes they were met and lists that among its assumptions.
- **Within a cent:** CMS starts from a more exact weight than it publishes, so its own lower rate can differ from Breaking B's by a cent.
- **Not stated by any source read:** how the cut beside a pass-through device falls on the lower rate. Breaking B takes the same share of it.

## Multiple and terminated procedures

| Case | Payment (S2, 40.4 and 40.5; S4 (e) and (f)) |
| --- | --- |
| Procedures CMS marks for discounting, same session | 100 percent of the highest, 50 percent of each other one; the last step |
| Bilateral procedure | Two procedures, on two lines (LT and RT; S10, chapter III) or as 2 units, so the same discount applies |
| Ended before the patient reaches the procedure room | None |
| Ended in the room, before anesthesia or the start | 50 percent, with no multiple procedure discount |
| Ended after anesthesia or the start | Full, and the multiple procedure discount can apply |
| Discontinued, no anesthesia required | 50 percent, with no multiple procedure discount |

The manual ranks procedures by the lower of the charge and the ASC amount (S2, 40.5); the regulation by the highest national unadjusted rate (S4 (e)). Breaking B follows the manual, which is how contractors process claims. Current Procedural Terminology (CPT) modifiers identify the terminated cases.

## Device credits

When the manufacturer replaces a device free or credits its cost, the center reports it on the procedure's line, and Medicare pays less (S2, 40.8; S6, the adjustment for no cost, full credit and partial credit devices):

| Modifier | Meaning | Taken off the national rate |
| --- | --- | --- |
| FB | Device free, or with full credit | The device's part of the rate, from addendum FF |
| FC | Credit of 50 percent or more of the device's cost, but not all | Half the device's part |

- **Device-intensive procedures only** (indicator J8), the ones CMS lists reduced prices for. On any other procedure the modifiers change nothing.
- **Order:** the reduced rate is rounded to the cent, then wage adjusted. The charge, the multiple procedure discount and the patient's 20 percent follow from the reduced amount.
- **No estimate:** a line with both modifiers, and one beside a separately paid device (J7). CMS does not want the modifiers for a credit on such a device, and the line does not say which device the credit was for.
- Addenda loaded before Breaking B read addendum FF are read again at the next check for new files, while CMS's page still lists them. Until then, a line that needs it has no estimate.

## Pass-through devices

A device with indicator J7 is paid on its own, at the contractor's price, so the payment for the procedure it is used in is cut by the share the code pair file (S12) gives for the two (S2, 40.7). The device's own payment does not change.

- **The share is what is removed:** the manual's example pays 0.992 of the rate for a share of 0.008. In the January 2026 file, 74 of 126 pairs have a share, up to 0.9096; the others have none.
- **Same center, same day.** Breaking B sees only the lines of the request; Medicare's contractors also look at other claims.
- **Which pairs count:** one for each unit of a device, in the file's order, and each pair once. A device that fits two procedures cuts the one listed first; its second unit cuts the other.
- **Breaking B's reading, where the manual is silent:** a procedure billed as two units or on two lines is cut once for a device, in one of the two. The multiple procedure discount ranks each unit, so of two units at $1,100 with one cut by $440, the whole one is paid in full and the cut one at half: $1,100 + $330. Where the charge is below the line's amount, the units share it equally. Two devices used in one procedure are two pairs, each cut taken from the full rate and together never more than that one procedure's payment.
- **Without a file for the date,** such as any in 2027 until CMS posts one, or without the license, no cut is taken and the procedure's estimate says so (`device_offset_not_applied`).

See [decision 0056](../adr/0056-asc-device-cut.md).

## Cost sharing

- **Standard:** the deductible, then 20 percent coinsurance (S2, 30; S4 (d)).
- **Preventive services:** codes marked `**` have no deductible or coinsurance (addenda AA and BB, notes 3 and 2). Neither do the drugs that prevent HIV, which the addenda do not mark (chapter 18 of the Claims Processing Manual, 250.3) and Breaking B's [list of preventive services](../adr/0052-preventive-services.md) has.
- **Adjusted copayment:** for a drug whose coinsurance the Inflation Reduction Act lowers, addendum BB lists the copayment for one unit, a share of the rate below 20 percent (note 1). Breaking B uses that share.
- **Colorectal screening that becomes diagnostic or therapeutic** (modifier PT): no deductible, and coinsurance of 15 percent from 2023 through 2026, 10 percent from 2027 through 2029, none from 2030 (S2, 30; S3; S13). PT on one line covers every surgical procedure the same ASC performed that day ([decision 0057](../adr/0057-screening-became-diagnostic.md)). For an ancillary service with PT, CMS does not say whether the lower coinsurance applies, so who pays is left open.

## How Breaking B prices it

- **When:** a line whose setting is **Ambulatory surgical center** (`asc`, place of service 24), for a code the addenda list on its date. The physician fee schedule then takes the facility rate, and offers the ASC setting only for codes the addenda list.
- **Location:** the ASC's CBSA, or its state's two-digit rural code, as the wage index lists them. Without one, a wage-adjusted line is unavailable and asks for it; the national rate is never shown as an amount (WS-01). A state listed with an index of zero, as New Jersey and Rhode Island are for 2026, has no rural area. Without a CBSA, the one the ZIP code lies in is used, labeled `cbsa_from_zip`: the Census Bureau's ZIP Code Tabulation Area of the same digits, placed by CMS's county to CBSA crosswalk for the year, when all its counties are in one CBSA ([decision 0041](../adr/0041-zip-code-areas.md)). Otherwise the line asks for the CBSA. The worksheet asks for the center's county and looks it up in the same crosswalk (WS-01).
- **Multiple procedures:** lines on one day with the same session label, or none, and the same area are one session: the CBSA entered, or else the one the ZIP code places the ASC in. Each unit counts as a procedure.
- **Units** must be whole: each is one time a service was performed, and a drug's are rounded up (chapter 17, 10 and 70; [JW and JZ FAQ](part-b-drugs.md#sources), answer 11).
- **Ancillary services:** paid only with a covered surgical procedure by the same ASC on the same date (S2, 40); lines with different CBSAs are different ASCs, and one without a CBSA can be either. An ancillary line with none in the request has the check skipped, since one may be on another claim. The check changes no amount, so an ancillary line that cannot be priced leaves the others theirs.
- **Tests and implanted devices:** of a test on the lists with a technical and a professional component, the ASC is paid the technical one and the clinician the professional one. Contractors deny anyone else's claim for the technical component or the whole test, and separately billed implantable devices (S2, 10.4 and 60.2), so a device the lists package has no equipment fee schedule estimate.
- **Drugs:** in the ASC setting, a drug the addenda list is paid to the ASC (S2, 40), so it gets the ASC estimate alone, not a Part B drug estimate as well. Without the addenda for the date, whether they list it is unknown, so the line has the ASC estimate, which says what is missing, and no Part B drug price in its place.
- **Supplied rates and web lookup:** ASC rates have no facility or non-facility setting, so a rate supplied for an ASC line, such as one for a contractor-priced device, has none. A rate typed for the physician fee schedule on an ASC line is its facility rate. A web lookup for an ASC line asks for the physician's facility amount, or an amount without a setting for any other payment system's rate.
- **Coding edits:** an ASC's lines are checked against the National Correct Coding Initiative (NCCI) practitioner tables (S10, S11), with the ASC's other lines only, since the practitioner is another provider. Medically unlikely edits for surgery assume one unit for both sides (S14), while an ASC bills two, and no source read says how the edit then counts them: units above a limit but no more than twice it are left undetermined, not denied ([coding edits](coding-edits.md)).
- **Not applied, and said so on the estimate:** payment rules for Level II modifiers other than FB, FC, LT, PT, RT, TC, JW and JZ (checked on a drug with payment indicator K2 as for [Part B drugs](part-b-drugs.md#units-and-discarded-drugs), and needing no check on a packaged one, N1). A line with a Level I modifier is unpriced, as in every system without a confirmed rule ([decision 0021](../adr/0021-payment-modifiers.md)), except the one for a distinct service: like XE, XP, XS and XU, it answers a [code pair edit](coding-edits.md) and changes no rate. It does not say that the procedures were in different sessions, so the discount follows the session labels.
- **Channels:** the worksheet, the Representational State Transfer (REST) application programming interface (API) and the Model Context Protocol (MCP) server. Bulk jobs do not price ASC lines: a comma-separated values (CSV) file has no setting column, and an 837P line's place of service is not mapped to the ASC setting ([bulk pricing](../bulk-and-edi.md#which-zip-code-prices-a-line)).

## Validation

The local licensed tier loads the October 2026 addenda under an accepted license, with the 2026 and 2027 wage indexes, and prices every row without a modifier of First Coast's October 2026 Florida ASC schedule (S8) at its CBSA: all 416 match (`AscLicensedTests`), and so do the reduced prices the schedule lists for modifiers FB and FC, on 78 of those rows. Its penalty prices, those of a center that missed quality reporting, match within a cent on every row, the reduced ones included: 260 rows are lower than the full price, and 103 of those are a cent off. They cover indicators G2, J8 and S2. First Coast's terms keep the comparison local, and most rows are Level I, so nothing from it is committed ([testing](../specification/testing.md)). For 2027, before any contractor's amounts exist, the same tier prices all 4,923 rows of the final rule's addenda that have a relative weight: each pays its weight times the conversion factor the rule's text states, $57.721 (S9), wage adjusted. It also checks that every share above zero in the January 2026 code pair file equals the procedure's device portion in addendum FF divided by its rate in addendum AA. No contractor's amount for a procedure beside a pass-through device was found to compare with. Synthetic engine tests cover each rule with made-up rates (`AscTests`).

## Open questions

Tracked in [open items](../open-items.md), 66, 68 to 71 and 98: ASC lines in bulk jobs, non-opioid alternatives and indicator L6, terminated procedures, reading each year's final rule, the multiple procedure ranking, Connecticut ZIP codes, and the 2027 code pairs.

## Related

- [Hospital outpatient prospective payment system](opps.md)
- [Physician fee schedule](physician-fee-schedule.md)
- [Rule coverage](../reference/rule-coverage.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
