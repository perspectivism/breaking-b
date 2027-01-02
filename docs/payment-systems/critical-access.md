# Critical access hospitals (PS-CAH)

How Medicare Part B pays a critical access hospital for its outpatients, and what Breaking B prices: the services of the clinicians the hospital bills for.

## Contents

- [Sources](#sources)
- [Who bills](#who-bills)
- [Payment for the clinicians](#payment-for-the-clinicians)
- [Who provided the service](#who-provided-the-service)
- [What is paid at cost](#what-is-paid-at-cost)
- [Equipment, braces and supplies](#equipment-braces-and-supplies)
- [How Breaking B prices it](#how-breaking-b-prices-it)
- [Inputs, limits and validation](#inputs-limits-and-validation)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Read on 2026-12-27.

| Ref | Source |
| --- | --- |
| S1 | [Medicare Claims Processing Manual, chapter 4](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c04.pdf), section 250 |
| S2 | [Medicare Claims Processing Manual, chapter 16](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c16.pdf), 30.3 |
| S3 | [Medicare Claims Processing Manual, chapter 18](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c18.pdf), 10.2.2.1; 120.1, read on 2027-01-01 |
| S4 | [National Correct Coding Initiative (NCCI) policy manual](https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-policy-manual), chapter 1, V |
| S5 | [Medicare Learning Network (MLN) Matters MM14342](https://www.cms.gov/files/document/mm14342-method-ii-critical-access-hospital-professional-billing-requirements-emergency-department.pdf): emergency department claims |
| S6 | [Medicare Claims Processing Manual, chapter 12](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c12.pdf), 190.6.1: telehealth |
| S7 | [Medicare Claims Processing Manual, chapter 20](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c20.pdf), 110.2: equipment, prosthetics and orthotics on a hospital's claim |

## Who bills

A critical access hospital bills its outpatient services on type of bill 85x. Medicare pays it 101 percent of its reasonable cost (S1, 250.1). Its clinicians are paid in one of two ways:

- **They bill for themselves** (the standard method). Each is paid under the [physician fee schedule](physician-fee-schedule.md) at the facility rate, as in any hospital.
- **The hospital bills for them** (the optional method, Method II). Their services are on the hospital's own claim, under revenue codes 096x, 097x and 098x, and Medicare pays the hospital more for them (S1, 250.2).

## Payment for the clinicians

`(facility rate - deductible and coinsurance) x 115 percent` (S1, 250.2). The allowed amount and the patient's share are what they would be anywhere else, so Medicare's payment and the patient's together come to more than the allowed amount.

**Telehealth** its clinicians give is billed with modifier GT and paid "at 80 percent of the MPFS amount" (Medicare physician fee schedule), without the 115 percent (S6).

[Anesthesia](anesthesia.md) is paid the same way from its own formula. The units on the hospital's claim are minutes (S1, 250.3).

## Who provided the service

Modifiers on the line say who did, and the share of the fee schedule amount follows (S1, 250.2 and 250.14):

| Modifier | Clinician | Share |
| --- | --- | --- |
| None | Physician | 100 percent |
| AE | Registered dietitian or nutrition professional | 85 percent |
| AH | Clinical psychologist | 100 percent |
| AJ | Clinical social worker, marriage and family therapist, or mental health counselor | 75 percent |
| AK | Physician who does not participate in Medicare | 95 percent |
| GF | Nurse practitioner, clinical nurse specialist or physician assistant | 85 percent |
| SB | Certified nurse-midwife | 100 percent |

## What is paid at cost

These have no published price, so no estimate: the line says that Medicare pays the hospital its cost.

- Services with only a hospital's part, such as a clinic visit, and the technical component of a test (S1, 250.2). For a code that no fee schedule lists, this is said where the hospital outpatient list has it as a hospital's service, packaged or not. Drugs, imaging drugs and supplies given to its patients are the hospital's too ([42 CFR 410.42](https://www.ecfr.gov/current/title-42/section-410.42)).
- Diabetes self-management training, `G0108` and `G0109`, under either method (S3, 120.1).
- Outpatients' laboratory tests (S2).
- Drugs, vaccines, and giving a vaccine when the hospital's own staff does. A vaccine a clinician gives is paid at the [locality rate](vaccine-administration.md#who-is-paid-another-way) (S3).

## Equipment, braces and supplies

Prosthetics, orthotics and equipment on type of bill 85x are "subject to fee schedule" (S7), so they are priced from the [DMEPOS fee schedule](dmepos.md), not at cost. The claim goes to an A/B MAC, so the hospital unit limits apply. Equipment that is not implanted (hospital outpatient status indicator Y) is billed to a DME MAC, whoever supplies it, and keeps the DME supplier limits ([which table](coding-edits.md#how-breaking-b-applies-them)).

## How Breaking B prices it

- **Setting.** Choose **Critical access hospital** as the place of service, or `criticalAccessHospital` in the REST API and MCP ([decision 0076](../adr/0076-critical-access-hospitals.md)). It is for a hospital that bills for its clinicians; where they bill for themselves, choose **Facility**.
- **Rate.** The physician fee schedule's facility rate, with every reduction that applies in a facility.
- **The 115 percent** is applied to Medicare's share after the deductible and coinsurance and before sequestration. S1 does not mention sequestration. A line with GT gets none, and its estimate says so.
- **Clinician.** A modifier above sets the practitioner, unless one was entered for the claim. Assignment is mandatory on the hospital's claim, so an entered non-assigned claim is refused.
- **Two components.** A test entered whole is priced for its professional component; the technical one is the hospital's, paid at cost.
- **Vaccines given** are priced as given by a clinician the hospital bills for, at the locality rate, and the estimate says so. S3 names the fee schedule rate and not the 115 percent, so none is added.
- **Coding edits.** The hospital unit limits apply, as S4 says for type of bill 85x. The hospital code pair edits are applied too; S4 does not name this bill type for them. One practitioner's lines on the claim are counted together; the hospital's own, paid at cost, are counted together, not with them ([how](coding-edits.md#how-breaking-b-applies-them)).
- **837I files.** On a type of bill 85x claim, lines under revenue codes 096x to 098x are priced as a clinician's, and equipment, braces and supplies from their fee schedule, or left to the contractor where it sets the price. The others are reported as paid at cost, with nothing to review unless a code or modifier is not in the code set ([837I files](../bulk-and-edi.md#837i-files)). No CMS Certification Number (CCN) is needed.

From April 24, 2026, a clinician's emergency department visit may be billed on type of bill 85x only for a service in the hospital's emergency department (S5). That changes who may bill, not the amount, and is not checked.

![A claim with the estimated total of $45.00, Medicare paying $40.57, a federal cut of $0.83 and the patient paying $9.00, with a note that Medicare pays this hospital 15 percent more for clinicians; under it the two lines, one at $45.00 and one paid at cost.](../screenshots/critical-access.png)

## Inputs, limits and validation

- **Inputs:** those of the [physician fee schedule](physician-fee-schedule.md#inputs-limits-and-validation) or [anesthesia](anesthesia.md#inputs-limits-and-validation), and the modifier that names the clinician.
- **Not told apart:** a hospital that Medicare pays the cost of its nurse anesthetists bills none of their services this way (S1, 250.3), which a claim does not show.
- **Not priced:** what is paid at cost. [Ambulance](ambulance.md) trips are priced from the fee schedule, though a hospital with no other ambulance within a 35 mile drive is paid its cost (S1, 250.5); the estimate says so.
- **Validation:** the manual's worked examples for anesthesia (S1, 250.3) match. For other services, no published amount with the 115 percent was found, so they are checked against the formula only.

## Open questions

1. Whether the hospital code pair edits apply to type of bill 85x ([open items](../open-items.md), 107).
2. Which adjustment codes a remittance uses for the added 15 percent ([open items](../open-items.md), 108).

## Related

- [Anesthesia](anesthesia.md)
- [Decision 0076: A place of service for critical access hospitals](../adr/0076-critical-access-hospitals.md)
- [Physician fee schedule](physician-fee-schedule.md)
- [Spec 2, section 4: payment systems](../../specs/02-application/spec.md#4-payment-systems)
