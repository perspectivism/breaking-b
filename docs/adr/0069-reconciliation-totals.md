# 0069: A payment reconciliation leads with what to work on

- **Status:** Accepted
- **Date:** 2026-12-25
- **Affected scope:** RCN-02, RCN-05, RES-03, DSN-06, DSN-08

## Context and problem statement

A payment reconciliation counted its lines by status and listed them in the job's order. It did not say how much Medicare may have paid short, a denied line looked like any underpayment or needed review, and on a long job the lines worth following up were spread over every page. A biller works denials, underpayments and overpayments separately, the largest first.

## Considered options

1. **Totals per result, denied lines a result of their own, most money to check first.**
2. **One net difference.** An overpayment would hide an underpayment, and each is followed up in its own way.
3. **The largest first as an optional sort.** The order nobody chooses is the one most people see.

## Decision outcome

Option 1, approved by the maintainer.

- **Totals.** The share of compared lines that match; the amount paid less than estimated and the amount paid more, never netted; denied lines with their charges and the allowed amounts estimated for them; lines not compared, by status. Compared and not compared lines add up to every line of the report. The totals are estimates for a person to check, and the report says so.
- **By code.** The same totals for each code with a line paid less or more than estimated, or denied, so a difference that repeats is raised once rather than claim by claim. The most money comes first: what was paid less, what was paid more and what was billed for denied lines. A denied line counts at its charge because every one has a charge, not every one has an estimate, and one column cannot mix the two. The screen shows five until asked for all, and no list when one code is every line, since the boxes then say it.
- **Denied.** Medicare allowed nothing and paid nothing for the line, and its adjustments add up to its charge. Where the remittance reports no allowed amount, every adjustment must also be in group CO or PR, whose meanings chapter 22, section 60.1, of the Medicare Claims Processing Manual gives, and none may be the deductible or coinsurance. A line whose estimate is a known $0, such as a packaged hospital service, is not denied. The estimated payment of a denied line is left out, since the remittance does not say what the patient's share would have been.
- **Several estimates for a line.** The one closest to what was reported comes first and gives the difference that is added up, the smallest the estimates allow.
- **One set of amounts.** The screen compares payments only: estimated, paid and the difference. The allowed amount, a second set beside it at first, is why a payment differs, so words under the result give it where it explains something. The REST API and downloads keep both.
- **The math on the screen.** **Show the math** opens the estimate's steps under its line, with the deductible and coinsurance the remittance reports. Opening the claim in the worksheet instead would lose the report, and price it without them.
- **No Ask box.** Nothing from an uploaded claim goes to an artificial intelligence (AI) model (BULK-08), so a box here could not answer about the claim it stands beside.
- **Order.** Set once, when the report is complete: differences in payment, or else in the allowed amount, and denied lines' charges, by size, then lines not compared, then matches. Pages, filters and downloads share it.
- **Screen.** A stacked bar and a box for each result, then the codes to check, either of which filters the lines, one at a time; ten lines a page, every other one shaded; the 835 files, provider-level adjustments and the comparison with an earlier day folded. Green joins the status colors for a payment that matches, always with an icon and words; amounts are never colored.
- **Reports made before** are made again by migration `0070_reconciliation_totals.sql`, from the 835 fields kept with the job.

### Consequences

- Good: the first page holds the lines most worth following up, and the totals say whether to look at all.
- Good: denials are no longer mixed with underpayments.
- Bad: a denial whose remittance uses another group code, or whose adjustments do not add up, still needs review.
- Bad: completing a report rewrites its rows once.

## Related

- [Decision 0024: Charts](0024-charts.md)
- [Decision 0042: Payment reconciliation](0042-payment-reconciliation.md)
- [Bulk pricing and EDI](../bulk-and-edi.md#payment-reconciliation)
- [REST API](../api.md#payment-reconciliation)
