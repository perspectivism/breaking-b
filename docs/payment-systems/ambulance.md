# Ambulance fee schedule (PS-AMB)

How Medicare Part B pays for ambulance transports, and how Breaking B prices them from the Centers for Medicare & Medicaid Services (CMS) files.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Choosing the amount](#choosing-the-amount)
- [Mileage](#mileage)
- [Several patients](#several-patients)
- [Dialysis reduction](#dialysis-reduction)
- [Paramedic intercept mileage](#paramedic-intercept-mileage)
- [Air ambulance destination](#air-ambulance-destination)
- [A patient who dies](#a-patient-who-dies)
- [Modifiers](#modifiers)
- [Cost sharing](#cost-sharing)
- [Formula check](#formula-check)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

S1 to S3 retrieved 2026-12-08, the rest 2026-12-09.

| Ref | Source |
| --- | --- |
| S1 | [Ambulance fee schedule public use files](https://www.cms.gov/medicare/payment/fee-schedules/ambulance/ambulance-fee-schedule-public-use-files) |
| S2 | [Medicare Claims Processing Manual, chapter 15](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c15.pdf) |
| S3 | [ZIP Code to Carrier Locality file](https://www.cms.gov/medicare/payment/fee-schedules) |
| S4 | [42 Code of Federal Regulations (CFR) 414.610](https://www.ecfr.gov/current/title-42/section-414.610), and its amendment at 91 Federal Register (FR) 71690 (document 2026-22743) |
| S5 | [Medicare Benefit Policy Manual, chapter 10](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/bp102c10.pdf) |

## Release files

S1 lists one file per calendar year for download from 2018, and the 2027 file is out. CMS says these files are informational: the Medicare Administrative Contractors (MACs) keep the official ones, which can vary slightly. Each result says so.

The rate file has one row per contractor, locality and Healthcare Common Procedure Coding System (HCPCS) Level II code, with urban, rural and super-rural (lowest quartile) amounts. Where the super-rural amount is marked not applicable, Breaking B uses the rural one: for mileage and air transports, which have no such increase (S4, (c)(5)), and for paramedic intercept (A0432).

## Choosing the amount

1. The ZIP code where the patient is picked up selects the fee schedule locality (S2, 20.1.6), through S3. Which contractor processes the claim is separate: for suppliers, it depends on where the vehicle is garaged (S2, 20.1.2). Ambulance uses the five-digit ZIP code (S2, 20.1.5, part 1).
2. S3's rural indicator sets the area: blank is urban, `R` rural, `B` super rural.
3. The level of service provided, not the vehicle, sets the code (S2, 20.1.3). Other items and services during the transport are not paid separately (S2, 20.1.1).
4. Each leg of a multi-leg transport is priced from its own pickup point (S2, 20.1.4).

Contractors treat a new ZIP code that is not in the file as urban unless they decide otherwise (S2, 20.1.5). Breaking B follows GEO-04 instead and asks for a location.

## Mileage

| Service | Rate |
| --- | --- |
| Ground, urban pickup | Urban mileage rate |
| Ground, rural or super-rural pickup, miles 1 to 17 | 1.5 times the rural mileage rate |
| Ground, rural or super-rural pickup, miles 18 and over | Rural mileage rate |
| Air | Urban or rural air mileage rate |

Only loaded miles count (S2, 20.2). Up to 100 miles, suppliers round up to a tenth of a mile; from 100 miles, to a whole mile (S2, 30.1.2). Other numbers of miles are refused. On an 837P, contractors default missing mileage units to 0.1 (S2, 30.1.2), and so does a [bulk job](../bulk-and-edi.md#field-rules); a line entered without units still asks for them.

## Several patients

When two patients share a trip, the amount for each is 75 percent of the base rate; for three or more, 60 percent. The mileage is divided by the number of patients. All count, whether or not Medicare covers them (S4, (c)(6); S5, 10.3.10). Modifier GM marks such a trip, and the number of patients is asked for. Lines of the same day that may be for the same trip, by their origin and destination modifiers or for lack of them, need it too: 1 says that a line is for another trip.

## Dialysis reduction

Non-emergency basic life support transports (A0428) of patients with end-stage renal disease to or from dialysis, and their mileage (A0425), are reduced by 23 percent for transports from October 1, 2018. The origin or destination code `G` or `J` in the modifier identifies them. The reduction comes after any add-ons (S2, 20.6; S4, (c)(8)). Mileage is reduced when the transport on the same day with the same modifier is A0428, so without that line Breaking B gives no allowed amount for it.

A0428 or A0425 without an origin and destination modifier is taken not to be for dialysis, and the check says so. Beside a dialysis trip on the same day, such a line gets no allowed amount until it has one.

## Paramedic intercept mileage

The mileage rate applies to every ground ambulance service except paramedic intercept (S2, 20.1.4 A.4). Ground mileage (A0425) pays nothing when every ground transport of its date and trip, by the origin and destination modifiers or for lack of them, is paramedic intercept (A0432). Beside any other ground transport of that trip, the mileage is taken to be for that transport and priced as usual.

## Air ambulance destination

Medicare pays an air ambulance only to a hospital (S2, 20.3; S5, 10.4.5). An air transport (A0430, A0431) whose modifier says that the trip ended elsewhere, and its mileage (A0435, A0436), are paid nothing. Paid are trips ending at a hospital (`H`), at a physician's office on the way to one (`X`), and at a site where another ambulance takes over (`I`); neither manual mentions the last, which Breaking B reads as on the way to a hospital. Mileage without a trip of its own follows the day's air transports when they all agree. Where the lines do not say, the trip is taken as one to a hospital, and the check asks for the modifier. A patient who dies before being loaded (modifier QL) is [priced apart](#a-patient-who-dies).

## A patient who dies

When the patient is pronounced dead after the ambulance is called and before being loaded (modifier QL), Medicare pays the basic life support base rate for a ground ambulance, or the air base rate, with no mileage and no rural increase (S5, 10.2.6 and 10.4.9). Breaking B uses the urban amount, and prices only A0428, A0429, A0430 and A0431 with QL. No reduction for several patients or for dialysis applies, since no one was transported.

Mileage of the same day and kind (ground or air) without QL gets no allowed amount when it may be for that trip, until it has QL or an origin and destination that differ from the transport's.

## Modifiers

A two-letter modifier says where the trip began and ended: the first letter D, E, G, H, I, J, N, P, R or S, the second one of these or X (S2, 30). The code set does not list these pairs, and a few look like other modifiers, such as GJ or GX; with A0425 to A0436 they mean only the trip: "While combinations of these items may duplicate other HCPCS modifiers, when billed with an ambulance transportation code, the reported modifiers can only indicate origin/destination" (S2, 30 A). A line is for one trip, so a line with two different pairs is refused, whichever of them the code set also lists.

TQ, a volunteer ambulance, and others [deny the line](README.md#modifiers-that-say-medicare-does-not-cover-a-line).

A transport is always one unit (S2, 30.2); other numbers are refused.

## Cost sharing

Medicare pays on the lesser of the charge and the fee schedule amount, for the transport and the mileage separately, and the supplier must accept assignment (S4, (a) to (c); S2, 10.4), so the estimate does not label it as an assumption. The reductions for dialysis trips and shared trips apply to the fee schedule amount (S4, (c)(6) and (c)(8)), so charge review compares the charge with the reduced amount. The Part B deductible and coinsurance apply (S2, 20.4).

## Formula check

S2 (20.1.4) gives the formulas; the increases of 2 percent (urban) and 3 percent (rural) for ground services and 22.6 percent (super rural) are in its chart, with dates that end in 2011; they now run through 2027 (S4). Tested on every rate row of the 2027 file:

| Amount | Result |
| --- | --- |
| Ground mileage, including miles 1 to 17 | Exact on all 109 rows |
| Super rural, 1.226 times the published rural amount | Exact on all 654 rows |
| Air mileage, rural | Exact on all 218 rows |
| Ground base rates | Within $0.02 on all 763 rows |
| Air base rates | Within $0.01 on all 218 rows |

So the 2027 file already includes the increases; the same formulas hold for every file from 2018 to 2027. Breaking B prices from the published amounts. Before using a release, it recomputes each amount from the same row's conversion factor, relative value and GPCI, within $0.02 for base rates and $0.01 for the rest, since S2 does not document CMS's intermediate rounding; a release with any other difference waits for an Admin ([Checks](../data-pipeline.md#checks)). So does one with a super-rural amount for mileage or an air transport, which no file from 2018 to 2027 has (read 2026-12-18): the increase is of "the base rate portion of the FS payment for all ground transports" (S2, 20.1.4 A.7), so pricing never uses such an amount either. The step that takes the amount says in words how CMS sets it for that kind of service, with S2 and S4 as sources ([Step-by-step math](../pricing-explanations.md#step-by-step-math)). For dates after 2027, when the increases end unless the law extends them, amounts with or without them pass.

## Inputs, limits and validation

- **Inputs:** code, date of service, pickup ZIP code, loaded miles, patients on board, origin and destination modifiers, charge.
- **Needs claim information (PS-05):** whether a dialysis patient has end-stage renal disease. Breaking B takes the modifier to mean so.
- **Priced as any other:** paramedic intercept (A0432), though it qualifies only in rural areas by its own definition (S5, 30.1.1); and [critical access hospitals](critical-access.md) that CMS pays outside the fee schedule (S4, (a)).
- **Not implemented:** the 10 percent reduction for organizations CMS told that they did not report cost data (S4, (c)(9)). The estimate says that it assumes the data was reported.
- **History:** yearly files from 2018 (S1).
- **Validation:** CMS's published amounts, and the formula check above on each new release.

## Open questions

1. Rounding after the reductions for dialysis and for several patients, and whether they come before the comparison with the charge. Breaking B rounds to the cent and compares last.
2. Which area's amount applies when the patient dies before being loaded. S5 rules out a rural adjustment; Breaking B uses the urban amount.

## Related

- [DMEPOS fee schedule](dmepos.md)
- [Part B drugs](part-b-drugs.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
