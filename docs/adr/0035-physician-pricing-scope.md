# 0035: What C1 prices on the physician fee schedule and for anesthesia

- **Status:** Accepted
- **Date:** 2026-12-11
- **Affected scope:** PS-PFS, PS-ANE, PS-10, ADJ-01 to ADJ-05, ADJ-08, ADJ-10, CPT-03, CODE-02, MOD-03, TST-04, WS-03; C1, C3

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

Milestone C1 prices the physician fee schedule (PFS) and anesthesia. Several things it touches depend on work in later milestones, or on facts no Centers for Medicare & Medicaid Services (CMS) source states. Each needed a choice that keeps estimates honest without guessing.

## Considered options

1. Build everything the PFS touches in C1, including the payment-modifier confirmation screen of [ADR 0021](0021-payment-modifiers.md) and the search of uploaded Current Procedural Terminology (CPT) descriptions.
2. Price what the published files and manual settle, leave a line unpriced with its reason where a rule waits for later work, and move the two features to C3.

## Decision outcome

Option 2.

- **Payment-modifier confirmation screen: in C3.** The rules it confirms are the reductions C3 completes (bilateral, multiple surgery, co-surgeons, team surgery, assistants, reduced and discontinued procedures). Until then, as ADR 0021 requires, a line with a CPT modifier is unpriced with _modifier_rule_unconfirmed_, except a modifier that picks its own row in CMS's relative value file, such as a professional component, whose amounts CMS publishes.
- **Discontinued procedures: no physician fee schedule rule.** The Claims Processing Manual's chapter 12 (Rev. 13753) sets no payment for a discontinued procedure under the physician fee schedule; its rules for one are the outpatient prospective payment system's and the ambulatory surgical center's. So no payment-modifier role exists for it, and a physician line with that modifier stays unpriced with _modifier_rule_unconfirmed_, as any modifier without a confirmed rule (ADR 0021).
- **Uploaded CPT descriptions with "not priced by Medicare": in C3.** Whether a fee schedule prices a Level I code is known only once every schedule that lists such codes is loaded; the clinical laboratory fee schedule comes in C2, so before then the label would be wrong for laboratory codes. Built in C3: a code is marked only when the physician, clinical laboratory, anesthesia base unit and drug files each have a release for the date loaded with its Level I rows, and no payment system lists the code ([search](../search.md#searching)).
- **Level I validity.** The Healthcare Common Procedure Coding System (HCPCS) code set is Level II only (CODE-02), so it no longer marks a Level I code or modifier unknown. The payment systems decide: their files list Level I rows only under a license, and a code none lists is _no_payment_system_. A payment system that does not read Level I modifiers, such as the drug, equipment and ambulance fee schedules, leaves a line with one unpriced with _modifier_rule_unconfirmed_.
- **Qualifying status from the data (ADJ-10).** A line has an estimate for a Qualifying Alternative Payment Model Participant (QP) and one for others only when its release publishes values for QPs, as CMS's releases from 2026 do; no date is built into the engine.
- **Reference amounts (PS-10).** The relative value file's layout documents no status's values for reference use, so a PFS line Medicare does not pay says CMS publishes no reference value.
- **Unsourced choices,** recorded as open items 53 to 55 and 57: the Merit-based Incentive Payment System (MIPS) adjustment comes before sequestration; the shortage area bonus is 10 percent of Medicare's payment after sequestration; the anesthesia amount is rounded once, to the cent; another injection does not bundle a status T injection; therapy units of equal practice expense rank by charge.
- **Anesthesia without a license.** Every anesthesia code is CPT, so the anesthesia system prices only where licensed base units are loaded, and its public tests use synthetic codes. The one code chapter 12 (50.G) gives no time units cannot be named in public software, so its minutes count.
- **Inputs (WS-03).** Practitioner type, participation, QP status and the MIPS adjustment are worksheet and request settings; a line can override the qualifying status. The place of service does not yet choose the setting; both rates are shown (open item 56). Since F1 an 837P line's place of service chooses it in bulk jobs ([bulk and EDI](../bulk-and-edi.md#facility-and-non-facility-rates)).
- **Unassigned claims (ADJ-05, ADJ-08).** Medicare pays the patient, so the patient owes the limiting charge less Medicare's payment after sequestration, which CMS's 2013 sequestration notice says reduces "Medicare's payment to beneficiaries for unassigned claims". ADJ-05's rule that sequestration never raises patient responsibility holds for cost sharing; on such a claim, what the patient owes on balance rises by it. An entered MIPS adjustment is applied the same way (open item 53).
- **Licensed tier (TST-04).** The PFS is compared with every Level II row of CMS's national payment amount file, read at run time from `data/licensed/`. Whether those rows may be committed as public expected values is the maintainer's decision on the file's terms, so none are (open item 58).

### Consequences

- Good: every estimate either follows a published file or manual section, or says why it cannot.
- Bad: until C3, lines with common CPT modifiers are unpriced, and uploaded descriptions are not searched.
- Bad: five choices rest on no CMS statement until the open items are settled.

## Related

- [ADR 0021: payment modifiers](0021-payment-modifiers.md)
- [ADR 0026: administration](0026-administration.md)
- [Anesthesia](../payment-systems/anesthesia.md)
- [Open items](../open-items.md)
- [Physician fee schedule](../payment-systems/physician-fee-schedule.md)
