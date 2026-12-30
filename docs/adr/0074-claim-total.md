# 0074: The worksheet shows one total for the claim

- **Status:** Accepted
- **Date:** 2026-12-26
- **Affected scope:** ENG-09, PS-04, RES-06, WS-09

## Context and problem statement

An estimate has totals for each payment system. The worksheet showed those and said they are never added up, so a claim of a vaccine, a visit and a laboratory test answered "Medicare pays under 3 fee schedules" where its reader looks for what the claim comes to. The payment systems say how each line is priced; the lines of one claim are still paid together.

## Considered options

1. **One total for the claim in the worksheet, wherever its lines' amounts can be added.**
2. **Each payment system's total only.** The reader adds them by hand.
3. **One total always.** It would add what a facility and a clinician are paid on claims of their own, an amount no one is paid.

## Decision outcome

Option 1, asked for by the maintainer.

- **What it adds.** Each line's allowed amount once, from the totals the engine returned for the claim. It is a range where the place of service or the clinician's status leaves several amounts. A line with no amount is left out and named.
- **Who pays.** What Medicare pays, the federal cut and what the patient pays, only where every payment system's own split adds up to its allowed amount, or Medicare or the patient pays another share than usual and the estimate says why (a claim that is not assigned, a critical access hospital's clinician, a therapy assistant, a quality payment adjustment); a range where the deductible was not entered or **Which one applies?** has no answer yet. An earlier line's open answer decides how much of the deductible is left for a later line, so the engine works the later line's shares out for each answer (`ifAnswered`) and the range runs from the lowest to the highest.
- **One total for each claim at a facility.** A hospital or an ambulatory surgical center bills its services on one claim and the clinician on another, so each has its own total and its own list of lines, and nothing adds the two. The engine says who is paid each amount (`payee`), and totals a payment system's amounts for one payee at a time: a hospital's therapy and a clinician's visit both come from the physician fee schedule. At a hospital, everything is the hospital's except the clinician's professional services and equipment that is not implanted, which a supplier bills to a Durable Medical Equipment Medicare Administrative Contractor (DME MAC) (Medicare Claims Processing Manual, [chapter 4](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c04.pdf), 10.1 and 10.1.1, and the OPPS's Addendum D1, status indicators A and Y). At an ambulatory surgical center, laboratory tests, equipment and ambulance trips are other suppliers', each a claim named after who bills it, such as **Laboratory’s claim** ([chapter 14](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c14.pdf), 10.3 and 10.4).
- **No total** for a line with two payments on one claim, amounts of different dates, or national amounts beside local ones. The estimate then says why and shows each payment system's amount. A line without an amount decides none of these.
- **Where.** At the top of the estimate, where **Price claim** brings the reader and which is also printed, and above **Price claim** in the panel that stays in view. Then each claim is listed line by line, as a remittance lists it, with the fee schedule each line is priced from; the lines add up to the claim's total. The payment systems follow as **Breakdown by fee schedule**, for how each amount was reached: a reader who looks for one line should not have to find its fee schedule first.
- **The REST API and MCP** keep each payment system's totals, with their payee, from which the web app adds up each claim's.

### Consequences

- Good: the first number after pricing is the one the reader came for.
- Good: an answer to **Which one applies?** narrows the total and its shares in place.
- Bad: a REST or MCP caller who wants a claim's total adds the payment systems' totals of its payee, with the same exceptions.

## Related

- [Decision 0038: ASC pricing](0038-asc-pricing.md)
- [Decision 0039: OPPS pricing](0039-opps-pricing.md)
- [Decision 0075: Each side is priced for what it bills](0075-parts-of-a-service.md)
- [Reading the result](../pricing-explanations.md#reading-the-result)
