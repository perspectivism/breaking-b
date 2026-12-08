# Ambulatory surgical center payment system (PS-ASC)

How Medicare Part B pays ambulatory surgical centers (ASCs), and how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) files. **Status: draft (Spec 2 A1).** Nothing here is implemented yet.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [Payment](#payment)
- [Multiple and terminated procedures](#multiple-and-terminated-procedures)
- [Cost sharing](#cost-sharing)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-08.

| Ref | Source |
| --- | --- |
| S1 | [ASC payment rates and addenda](https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-payment-rates-addenda) |
| S2 | [Medicare Claims Processing Manual, chapter 14](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c14.pdf) |
| S3 | [Medicare Claims Processing Manual, chapter 18](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c18.pdf) |

## Release files

S1 lists quarterly files. The October 2026 file is a direct link; most older ones go through CMS's American Medical Association (AMA) license page at `/apps/ama/license.asp?file=`, a pattern ING-21 does not name yet. The files carry Current Procedural Terminology (CPT) content and have not been downloaded: they need accepted terms (CPT-09).

## Payment

1. Start from the published ASC rate, usually a percentage of the hospital outpatient rate (S2, 40).
2. Adjust half of it by the pre-reclassification wage index of the ASC's core-based statistical area, unlike hospitals (S2, 30): `rate x (0.5 x wage index + 0.5)` (S2, 40.2, which gives the labor share as 50 percent).
3. Take the lesser of that and the actual charge, line by line (S2, 30 and 40). Section 40 words this as "the lower of 80 percent of actual charges or the ASC payment rate"; this document follows section 30, whose shares are consistent.

Not wage-adjusted (S2, 40.2): corneal tissue acquisition, pass-through drugs and devices, brachytherapy sources, the new technology lens adjustment, and separately paid drugs and biologicals.

Pass-through devices, corneal tissue and unclassified drugs are priced by the contractor (S2, 40), so they follow PS-03. Ancillary services need a covered surgical procedure by the same ASC on the same date (S2, 40).

## Multiple and terminated procedures

| Case | Payment (S2, 40.4 and 40.5) |
| --- | --- |
| Several procedures subject to discounting, same session | 100 percent of the highest, 50 percent of each other one; applied last |
| Bilateral procedure | Reported as two procedures, so the same discount applies |
| Ended before the patient reaches the procedure room | None |
| Ended in the room, before anesthesia or the start | 50 percent, with no multiple procedure discount |
| Ended after anesthesia or the start | Full, and the multiple procedure discount can apply |
| Discontinued, no anesthesia required | 50 percent, with no multiple procedure discount |

Procedures rank by the lower of the charge and the ASC amount. CPT modifiers identify the terminated cases.

## Cost sharing

After the deductible, Medicare pays 80 percent of the lesser of the actual charge and the wage-adjusted rate, and the patient 20 percent of it (S2, 30). Colorectal cancer screening procedures have no deductible. When one becomes diagnostic or therapeutic, marked by modifier PT, coinsurance is 15 percent from 2023 through 2026, 10 percent from 2027 through 2029, and none from 2030 (S3).

## Inputs, limits and validation

- **Inputs:** code, date of service, the ASC's location, modifiers, charge, and the other procedures in the session.
- **Needs claim information (PS-05):** when a terminated procedure ended, if no modifier states it.
- **History:** quarterly files on S1; how far back is not checked.
- **Validation:** published rates before wage adjustment. CMS's pricer programs are not yet evaluated (PS-07).

## Open questions

1. Where the wage index file is on S1, and its terms. S2 (30.1) says the wage indices are there.
2. The addenda's layout and payment indicators.

## Related

- [Hospital outpatient prospective payment system](opps.md)
- [Physician fee schedule](physician-fee-schedule.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
