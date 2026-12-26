# 0074: The worksheet shows one total for the claim

- **Status:** Accepted
- **Date:** 2026-12-26
- **Affected scope:** ENG-09, PS-04, RES-06, WS-09

## Context and problem statement

An estimate has totals for each payment system. The worksheet showed those and said they are never added up, so a claim of a vaccine, a visit and a laboratory test answered "Medicare pays under 3 fee schedules" where its reader looks for what the claim comes to. The payment systems say how each line is priced; the lines of one claim are still paid together.

## Considered options

1. **One total for the claim in the worksheet, wherever its lines' amounts can be added.**
2. **Each payment system's total only.** The reader adds them by hand.
3. **One total always.** It would add what a facility and a clinician are paid on claims of their own, and count twice a line that two payment systems pay.

## Decision outcome

Option 1, asked for by the maintainer.

- **What it adds.** Each line's allowed amount once, from the totals the engine returned. It is a range where the place of service or the clinician's status leaves several amounts. A line with no amount is left out and named.
- **Who pays.** What Medicare pays, the federal cut and what the patient pays, only where every payment system's own split adds up to its allowed amount; a range where the deductible was not entered.
- **No total** for a facility's payment beside a clinician's, a line two payment systems pay, amounts of different dates, or national amounts beside local ones. The estimate then shows each payment system's amount.
- **Where.** At the top of the estimate, where **Price claim** brings the reader and which is also printed, and above **Price claim** in the panel that stays in view. The payment systems follow as **Breakdown by fee schedule**.
- **The engine is unchanged.** The REST API, MCP and exports keep each payment system's totals, from which the web app adds up its one.

### Consequences

- Good: the first number after pricing is the one the reader came for.
- Good: an answer to **Which one applies?** narrows one number in place.
- Bad: a REST or MCP caller who wants one total adds the payment systems' totals, with the same exceptions.

## Related

- [Decision 0038: ASC pricing](0038-asc-pricing.md)
- [Decision 0039: OPPS pricing](0039-opps-pricing.md)
- [Reading the result](../pricing-explanations.md#reading-the-result)
