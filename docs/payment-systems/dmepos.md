# DMEPOS fee schedule (PS-DME)

How Medicare Part B pays for durable medical equipment, prosthetics, orthotics and supplies (DMEPOS), and how Breaking B prices it from the Centers for Medicare & Medicaid Services (CMS) files.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Payment formula](#payment-formula)
- [Choosing the amount](#choosing-the-amount)
- [Payment categories](#payment-categories)
- [Parenteral and enteral nutrition](#parenteral-and-enteral-nutrition)
- [Zero amounts](#zero-amounts)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-08; S1 to S7 read again on 2026-12-18.

| Ref | Source |
| --- | --- |
| S1 | [DMEPOS fee schedule files](https://www.cms.gov/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule) (landing page; one page per release) |
| S2 | [DME26-D release](https://www.cms.gov/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme26-d) (October 2026) |
| S3 | `DMEREAD 2026.pdf` in S2: contents, update schedule, record layouts |
| S4 | `DMEBACK 2026.pdf` in S2: payment methodology |
| S5 | [Medicare Claims Processing Manual, chapter 20](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c20.pdf) |
| S6 | [Medicare Learning Network (MLN) Matters MM14697](https://www.cms.gov/files/document/mm-14697-dmepos-fee-schedule-cy-2027-update.pdf): calendar year 2027 update |
| S7 | [42 Code of Federal Regulations (CFR) 414.202](https://www.ecfr.gov/current/title-42/section-414.202), [414.210](https://www.ecfr.gov/current/title-42/section-414.210), [414.226](https://www.ecfr.gov/current/title-42/section-414.226) and [414.229](https://www.ecfr.gov/current/title-42/section-414.229): definitions, general rules, oxygen and capped rental, as of 2026-12-07 |
| S8 | [Oxygen and Oxygen Equipment, policy article A52514](https://www.cms.gov/medicare-coverage-database/view/article.aspx?articleId=52514) (DME MACs; revision effective 2023-04-01, retrieved 2026-12-17) |
| S9 | [42 CFR 414.102](https://www.ecfr.gov/current/title-42/section-414.102) and [414.104](https://www.ecfr.gov/current/title-42/section-414.104): fees for parenteral and enteral nutrition, retrieved 2026-12-27 |
| S10 | [Enteral Nutrition, policy article A58833](https://www.cms.gov/medicare-coverage-database/view/article.aspx?articleId=58833) (DME MACs; revision effective 2023-10-01, retrieved 2026-12-27) |

## Release files

The landing page links one page per release, and the DME26-D page has one direct ZIP link. No license page was found on that route; the terms of each file are still to be recorded (ING-20). On 2026-12-18 it listed [DME27](https://www.cms.gov/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme27), for January 2027.

CMS says the January release is the primary update, with later ones in July and, as necessary, in April and October, each a complete replacement (S3). DME26-D contains:

| File | Content |
| --- | --- |
| `DMEPOS_OCT` | Fee schedule, as a grid (comma-separated values (CSV), Excel) and as one record per code, modifiers and state (text) |
| `DME Rural Zip Code Quarter 4 2026` | Rural ZIP codes |
| `Former CBA Fee Schedule File`, `Former CBA ZIP Code File` | Amounts and ZIP codes for former competitive bidding areas (CBAs) |
| `Former CBA National Mail-Order DTS Fee Schedule` | Mail-order diabetic testing supplies (KL modifier) |

Every code in the October 2026 fee schedule grid has the Healthcare Common Procedure Coding System (HCPCS) Level II shape. The parenteral and enteral nutrition (PEN) file that S3 describes is in the January 2025, July 2025, January 2026 and January 2027 archives and not in this one; [its own section](#parenteral-and-enteral-nutrition) says how the others are priced.

**Loaded:** the text file, because it has the rural and gap-fill indicators the grid lacks; the ZIP code files; the former CBA and mail-order amounts; and the nutrition file's text copy where a release has one. In the former CBA file, a cell holding only a period means the area has no amount for that item.

## Payment formula

Medicare pays 80 percent of the lower of the actual charge and the fee schedule amount, less any unmet deductible. The beneficiary owes 20 percent of that lower amount, plus any unmet deductible (S4). S4 states this for durable medical equipment (DME), prosthetics and orthotics, PEN, surgical dressings, and therapeutic shoes and inserts, and an 80 percent lesser-of rule for lymphedema items. Sequestration is not covered in S4.

## Choosing the amount

The state is where the beneficiary has a permanent residence (S5, section 10), not where the supplier is. In the text file (S3, attachment A-2):

1. If the rural indicator is not `R`, the updated fee schedule amount prices the claim.
2. If it is `R`, the rural amount is in the original base year fee field. That field is otherwise not used for pricing.

Breaking B looks in this order and takes the first amount it finds for the code and modifiers:

1. Mail order (KL modifier): one national amount.
2. The former competitive bidding area of the ZIP code.
3. The rural amount of the state, if the ZIP code is rural and there is one.
4. The state amount.

Of the modifiers on the line, those that any amount in the release depends on must match a published combination exactly; otherwise there is no price. One with no payment rule here changes nothing, and is reported.

**Oxygen.** Modifiers for less than 1 liter a minute halve the stationary amount, and for more than 4 raise it by half (S5, 130.6). Above 4 liters, Medicare pays that increase or the portable equipment, whichever is higher, never both (S7, 414.226(g)(2)). So QG and QR cannot be used with portable equipment within 30 days; QF and QB, whose published amounts allow for it, go on both lines (S5, 130.6). The October 2026 and January 2027 fee files publish rows for QF and QB but none for the other flow modifiers (checked 2026-12-16); should CMS publish one, Breaking B takes its amount as is and applies no share again. Breaking B gives no amount for lines that contradict this. Since the flow can change from month to month, it compares a QF or QB line with the one nearest in date; of two as near on different days, the one that agrees.

**Oxygen contents.** "No payment can be made for oxygen contents in a month in which payment is made for stationary equipment" (S8): the rent of stationary equipment (E0424, E0439, E1390, E1391) includes stationary and portable contents. Breaking B pays nothing for contents (E0441 to E0444, E0447) dated within the month from the date of a stationary rental (RR) on the same request, in months 1 to 36 or a month not entered. Other contents are priced, and the check says claims history is needed: they are paid apart only after the stationary rent ends, for equipment the patient owns, or with portable equipment alone (S8). A rental line that cannot be estimated, for a modifier conflict or a missing ZIP code, leaves its month's contents unestimated (`linked_line_unavailable`), since S8 withholds them only where the rent is paid. "No more than 1 unit of service (UOS) for stationary contents and/or 1 UOS for portable contents per month are billable" (S8): a contents line of more than 1 unit, or a second line of stationary (E0441, E0442) or portable (E0443, E0444, E0447) contents whose month overlaps one entered before it, a month counted from each line's date of service, is refused as `input_invalid`.

Codes not adjusted with competitive bidding information have amounts only in the non-rural columns (S3), and rural fees do not apply in non-continental areas. So a rural ZIP code uses the rural amount only where one is published.

A ZIP code is rural when at least half its area is estimated to be outside any metropolitan statistical area, or when it is a low-density area excluded from a competitive bidding area (S3, citing S7); the quarterly rural ZIP file lists them. The ZIP code of the address that prices the claim decides (S6). Former CBAs have their own amounts for competitively bid items (S4).

## Payment categories

Category names are from S3, payment rules from S4.

| Code | Category | Rule |
| --- | --- | --- |
| CR | Capped rental | Rental for up to 13 months of continuous use, then the beneficiary owns the item. Months 1 to 3: the fee schedule amount. From month 4: 75 percent of it, or 40 percent for power wheelchairs. Complex rehabilitative power wheelchairs can be purchased in month 1, at the months 1 to 3 rental fee divided by 0.15 |
| FS | Frequently serviced | Rental while medically necessary; never bought. A knee motion device (E0935) is paid by the day, for at most 21 days after surgery (S5, 30.2 and 30.2.1) |
| IL | Intraocular lenses | National amounts for certain lenses |
| IN | Inexpensive or routinely purchased | New, used or rental; total payments cannot exceed the new purchase fee |
| LC | Lymphedema compression | National amounts |
| LT | Labor rates | Set by contractors, updated annually |
| OS | Ostomy, tracheostomy and urological | Purchase |
| OX | Oxygen | Monthly rental, ending after 36 months of continuous use; contents and some maintenance continue |
| PO | Prosthetics and orthotics | Purchase; regional amounts |
| SC | Splints and casts | National amounts |
| SD | Surgical dressings | Statewide amounts |
| SU | Supplies | Purchase |
| TE | Transcutaneous electrical nerve stimulators | Rental at 10 percent of the purchase price for each of 2 months; a later purchase is not reduced by it (S5, 30.1.2). CMS publishes only the purchase price. Breaking B counts a unit as a month |
| TS | Therapeutic shoes | Prosthetics and orthotics method |

Modifiers mark the rental month: KH the first, KI the second or third, KJ the fourth to fifteenth (S5, 130.9). The fifteen comes from an older purchase option (S5, 30.5 to 30.5.2); for items furnished since 2006 the cap is 13 months (S7, 414.229(f)). Without a modifier, the rental month is an input; months 1 to 3 pay the same, so any of them agrees with KH or KI, and a month the modifier does not mark is refused. A unit is an item, not a month: CMS's unit limits for these items are per date of service. An assigned purchase claim that does not say new or used pays the used fee (S5, 130.9). Rules that depend on earlier rentals need claim history (PS-05).

Customized items have no fee schedule amount; the contractor prices each one (S4), so they are unpriced (PS-03).

## Parenteral and enteral nutrition

Pumps, supply kits, formulas and tubes for feeding by tube or vein (the B codes), and the pole for them (E0776 with BA), have their fees in a file that is only in some releases. Medicare pays 80 percent of the lesser of the charge and the fee (S9).

- **Which release.** A release without the file takes the fees of the newest earlier release of the same year that has it, and the math names that release ([decision 0077](../adr/0077-nutrition-fees.md)).
- **Amount.** The state's, or its rural amount for a rural ZIP code where one is published, as for other items. The parenteral codes have one national amount, which the file lists under every state.
- **Pump rental** (B9002, B9004, B9006 with modifier RR) is paid for at most 15 months of a period of medical need (S5, 30.7.1). The rental month is optional: every month of the 15 pays the same, and a later one is paid nothing. The manual says that payment policies "generally follow the rules for capped rental items", whose rent falls from month 4, but neither S9 nor the fee file reduces a pump's, so Breaking B does not ([open items](../open-items.md), 105).
- **By mouth.** With modifier BO, which says that the nutrition was taken by mouth, nothing is paid: it is not covered (S10).
- **Not checked:** rent already paid, which counts toward the 15 months and comes off a later purchase (S5, 30.7.1); more than one supply kit a day where the claim's dates are not known ([ranges of dates](coding-edits.md#how-breaking-b-applies-them)); and items a kit already includes.

## Zero amounts

A zero is never loaded as a $0 price (ING-05):

| Zero in | Reading |
| --- | --- |
| Rural column of the grid | No rural amount is published; use the non-rural amount where the code was not adjusted with competitive bidding information (S3) |
| Ceiling or floor | Not subject to one (S3) |
| Updated fee schedule amount, gap-fill indicator `1` | The contractor needs to gap-fill the base amount (S3); unpriced |
| Updated fee schedule amount, any other case | Not explained in S3; unpriced, with the reason |

The gap-fill indicator is also `1` on many records with a non-zero amount, so it does not by itself mean a code is unpriced.

## Inputs, limits and validation

- **Inputs:** code, date of service, the beneficiary's state and ZIP code, modifiers, units, charge; new, used or rental; rental month.
- **Needs claim history (PS-05):** months already rented, days already paid for a knee motion device, earlier payments toward a purchase cap, whether oxygen use was continuous, and the rent already paid for an inexpensive or routinely purchased item later bought: used (UE), it is paid the lower of the charge and the used purchase fee less that rent (S5, 30.1.1, Used Rental Equipment); new (NU), enough that rent and purchase together reach the new purchase fee, at most the charge (S5, 30.1.1). The purchase is priced at its fee, and the check says so. An oxygen equipment rental (RR) for a rental month after the 36th is paid nothing (S7, 414.226(a)(1)); contents are paid apart only in a month with no stationary rent (S8).
- **History:** S1 lists earlier releases; how far back is not checked.
- **Rounding:** to the cent after each calculated step; no CMS source states it. Charges are in dollars and cents.
- **Units:** the amount for one, times the units.
- **Modifiers without an amount:** RT and LT say which side an item is for and KX that its documentation is on file, in the words of CMS's code file, and the fee file has no amount by them, so they change none. EY and others [deny the line](README.md#modifiers-that-say-medicare-does-not-cover-a-line). Any other modifier the fee file does not list leaves the check of modifiers partial, with a note.
- **Supplies used in a visit:** a supply with status P on the [physician fee schedule](physician-fee-schedule.md#how-breaking-b-prices-it) is priced here and labeled: Medicare pays nothing more for it when it is used during a physician's visit.
- **Not covered:** American Samoa, Guam, the Northern Mariana Islands and the freely associated states, for which the file has no amounts; maintenance and servicing fees without a published amount; the few nutrition amounts in the former CBA file.
- **Validation:** [CMS's published amounts](../accuracy.md), for nutrition those of ten places in the January 2027 grid. No independent CMS calculator was found.

Each rule and its limits: [rule coverage](../reference/rule-coverage.md#durable-medical-equipment-prosthetics-orthotics-and-supplies).

## Open questions

1. KE-modifier records with a zero non-rural amount but a rural amount (14,455 in October 2026): which amount applies outside rural areas? Until answered, none is given there, and the line says that Medicare publishes the amount only for rural ZIP codes.
2. Records with a zero amount and no gap-fill indicator (203 in October 2026). No amount is given.
3. Whether the permanent residence also decides the former CBA. Breaking B uses the one ZIP code entered, where the patient lives.
4. The rules for combining modifiers that have no published amount together.
5. Whether a nutrition pump's rent falls from month 4 ([open items](../open-items.md), 105).
6. The infusion pumps and drugs whose coverage expands on April 1, 2027 (S6): the DME MACs are to list them before that date.

## Related

- [Accuracy](../accuracy.md)
- [Payment systems](README.md)
- [Open items](../open-items.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
