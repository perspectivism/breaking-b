# Payment systems

How Medicare Part B pays for each kind of service, from Centers for Medicare & Medicaid Services (CMS) sources, and what Breaking B does with it. Billers find the rules and what to enter in the first parts of each page; developers find the sources, the tests and the open questions at its end.

| System | Priced by this version |
| --- | --- |
| [Ambulance](ambulance.md) | Yes |
| [Ambulatory surgical centers](asc.md) | Yes |
| [Anesthesia](anesthesia.md) | Yes |
| [Clinical laboratory](clinical-lab.md) | Yes |
| [Critical access hospitals](critical-access.md) | The clinicians the hospital bills for; its own services are paid at cost |
| [Hospital outpatient](opps.md) | Yes, with the [2027 changes](opps.md#changes-in-2027) |
| [Durable medical equipment, prosthetics, orthotics and supplies (DMEPOS)](dmepos.md) | Yes |
| [Part B drugs](part-b-drugs.md) | Yes |
| [Physician services](physician-fee-schedule.md) | Yes |
| [Vaccine administration](vaccine-administration.md) | Yes |

Other Part B systems, such as dialysis and opioid treatment, are [out of scope](../adr/0016-payment-scope.md). A code that only they pay is unsupported, never $0.

## In every system

- **Several systems:** a code that more than one pays is priced in each, side by side. They are never added together.
- **Order of rules:** each system has its own, in [rule precedence](../specification/pricing-engine.md#rule-precedence). Two rules with no stated order stop the engine from starting.
- **No national price:** where the Medicare contractor sets the price, it is priced from [the contractor's published fees](contractor-fees.md) where they are loaded: First Coast's for Florida. Otherwise there is no estimate unless you [supply a rate](../pricing-explanations.md#your-own-rate).
- **Payment status:** where CMS's status means no separate payment, Medicare's payment is a known $0, with the status and its source.
- **Claims history:** a rule that needs earlier claims is listed as skipped, never guessed.
- **Coding edits:** each line is checked against the [National Correct Coding Initiative (NCCI) edits](coding-edits.md) for its kind of claim; a denied line is allowed $0.
- **Coverage modifiers:** some modifiers say that Medicare does not cover a line, whatever pays for it ([below](#modifiers-that-say-medicare-does-not-cover-a-line)).

[Rule coverage](../reference/rule-coverage.md) lists each rule; [accuracy](../accuracy.md), what was compared with CMS's amounts.

## Modifiers that say Medicare does not cover a line

The biller says with a modifier whether Medicare is expected to cover a line, and whether the patient signed an Advance Beneficiary Notice of Noncoverage (ABN). Breaking B reads them in every payment system, unless the table names one. Sources, read 2026-12-29: Medicare Claims Processing Manual, [chapter 1](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c01.pdf), 60.4.2 and 60.5; [chapter 15](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c15.pdf), 30 and 30.2.4; [chapter 20](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c20.pdf), 100.4 and 120 to 120.1.

| Modifier | Says | Medicare | The patient owes |
| --- | --- | --- | --- |
| EY, on DMEPOS and nutrition | No order from a physician or other practitioner | Denied, $0 | Not stated by CMS, so unknown |
| GA | A denial is expected, and the patient signed an ABN | Priced as usual, labeled `denial_expected` | The usual share; the charge if Medicare denies it |
| GL, on DMEPOS and nutrition | An upgrade given free of charge | Paid as usual: the item billed is the one Medicare covers | The usual share |
| GX | The patient was told, by choice, that Medicare does not cover it | Denied, $0 | The charge |
| GY | The law excludes it | Denied, $0 | The charge |
| GZ | A denial is expected, and the patient signed no ABN | Denied, $0 | Nothing |
| TQ, on ambulance trips | A volunteer ambulance gave the transport | Denied, $0 | Nothing |

- With GZ beside another of these, GZ decides. On an ambulance trip, GX says where it [began and ended](ambulance.md#modifiers).
- When the patient owes the charge and none is entered, their share is unknown (`charge_owed`), and the result asks for it.
- A denied line takes no part in the rules across lines, such as the multiple procedure reduction.
- These change no amount: AI, CR, FS, GC, GE, GK, GV, GW, KX, Q5 and Q6. They name the clinician, the visit or the reason, or say that documentation is on file.

## Related

- [Medicare contractor fees](contractor-fees.md)
- [Known limitations](../known-limitations.md)
- [Pricing engine](../specification/pricing-engine.md)
- [Pricing explanations](../pricing-explanations.md)
