# Ambulance fee schedule (PS-AMB)

How Medicare Part B pays for ambulance transports, and how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) files. **Status: draft (Spec 2 A1).** Nothing here is implemented yet.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Choosing the amount](#choosing-the-amount)
- [Mileage](#mileage)
- [Dialysis reduction](#dialysis-reduction)
- [Cost sharing](#cost-sharing)
- [Formula check](#formula-check)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-08.

| Ref | Source |
| --- | --- |
| S1 | [Ambulance fee schedule public use files](https://www.cms.gov/medicare/payment/fee-schedules/ambulance/ambulance-fee-schedule-public-use-files) |
| S2 | [Medicare Claims Processing Manual, chapter 15](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c15.pdf) |
| S3 | [ZIP Code to Carrier Locality file](https://www.cms.gov/medicare/payment/fee-schedules) |

## Release files

S1 lists one file per calendar year for download from 2018, and the 2027 file is out. CMS says these files are informational: the Medicare Administrative Contractors (MACs) keep the official ones, which can vary slightly. The links are direct; the terms of each file are still to be recorded (ING-20).

The rate file has one row per contractor, locality and Healthcare Common Procedure Coding System (HCPCS) Level II code, with urban, rural and super-rural (lowest quartile) amounts.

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

Only loaded miles count (S2, 20.2). Up to 100 miles, suppliers round up to a tenth of a mile; from 100 miles, to a whole mile (S2, 30.1.2).

## Dialysis reduction

Non-emergency basic life support transports (A0428) of patients with end-stage renal disease to or from dialysis, and their mileage (A0425), are reduced by 23 percent for transports from October 1, 2018. The origin or destination code `G` or `J` in the modifier identifies them. The reduction comes after any add-ons (S2, 20.6).

## Cost sharing

The Part B deductible and coinsurance apply (S2, 20.4). S2 states the lesser of the billed charge and the fee schedule amount for rural mileage (20.1.4).

## Formula check

S2 (20.1.4) gives the formulas; the increases of 2 percent (urban) and 3 percent (rural) for ground services and 22.6 percent (super rural) are in its chart, with dates that end in 2011. Tested on every rate row of the 2027 file:

| Amount | Result |
| --- | --- |
| Ground mileage, including miles 1 to 17 | Exact on all 109 rows |
| Super rural, 1.226 times the published rural amount | Exact on all 654 rows |
| Air mileage, rural | Exact on all 218 rows |
| Ground base rates | Within $0.02 on all 763 rows |
| Air base rates | Within $0.01 on all 218 rows |

So the 2027 file already includes the increases. **Proposed for the engine:** use the published amounts and never recompute base rates, because CMS's intermediate rounding is not documented in S2.

## Inputs, limits and validation

- **Inputs:** code, date of service, pickup ZIP code, loaded miles, origin and destination modifiers, charge.
- **Needs claim information (PS-05):** whether a dialysis patient has end-stage renal disease, unless the modifier shows it.
- **History:** yearly files from 2018 (S1).
- **Validation:** CMS's published amounts and the formula check above.

## Open questions

1. The current law for the add-on increases. A CMS announcement seen in search results says they run through December 31, 2027; not yet read at its source.
2. The lesser-of rule for base rates.
3. Payment for several patients on one trip (modifier GM; Medicare Benefit Policy Manual, chapter 10) and for a patient pronounced dead (modifier QL).
4. Rounding when mileage crosses mile 17 or the dialysis reduction applies.

## Related

- [DMEPOS fee schedule](dmepos.md)
- [Part B drugs](part-b-drugs.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
