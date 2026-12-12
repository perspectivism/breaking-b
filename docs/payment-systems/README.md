# Payment systems

How Medicare Part B pays for each kind of service, from Centers for Medicare & Medicaid Services (CMS) sources, and what Breaking B does with it.

| System                                          | Priced by this version |
| ----------------------------------------------- | ---------------------- |
| [Ambulance](ambulance.md)                       | Yes                    |
| [Ambulatory surgical centers](asc.md)           | Yes                    |
| [Anesthesia](anesthesia.md)                     | Yes                    |
| [Clinical laboratory](clinical-lab.md)          | Yes                    |
| [Hospital outpatient](opps.md)                  | Not yet                |
| [Medical equipment and supplies](dmepos.md)     | Yes                    |
| [Part B drugs](part-b-drugs.md)                 | Yes                    |
| [Physician services](physician-fee-schedule.md) | Yes                    |

Other Part B systems, such as dialysis and opioid treatment, are [out of scope](../adr/0016-payment-scope.md). A code that only they pay is unsupported, never $0.

## In every system

- **Several systems:** a code that more than one pays is priced in each, side by side. They are never added together.
- **Order of rules:** each system has its own, in [rule precedence](../specification/pricing-engine.md#rule-precedence). Two rules with no stated order stop the engine from starting.
- **No national price:** where the Medicare contractor sets the price, it is priced from [the contractor's published fees](contractor-fees.md) where they are loaded: First Coast's for Florida. Otherwise there is no estimate unless you [supply a rate](../pricing-explanations.md#your-own-rate).
- **Payment status:** where CMS's status means no separate payment, Medicare's payment is a known $0, with the status and its source.
- **Claims history:** a rule that needs earlier claims is listed as skipped, never guessed.
- **Coding edits:** each line is checked against the [National Correct Coding Initiative (NCCI) edits](coding-edits.md) for its kind of claim; a denied line is allowed $0. An ambulatory surgical center's lines are not, since CMS does not say which tables apply to them.

[Rule coverage](../reference/rule-coverage.md) lists each rule; [accuracy](../accuracy.md), what was compared with CMS's amounts.

## Related

- [Medicare contractor fees](contractor-fees.md)
- [Known limitations](../known-limitations.md)
- [Pricing engine](../specification/pricing-engine.md)
- [Pricing explanations](../pricing-explanations.md)
