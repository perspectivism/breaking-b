# Pricing explanations

How to read an estimate: its amounts, why one is missing, and where every number comes from. The engine described here is in `src/BreakingB.Engine`; the [REST API](api.md) and [MCP server](mcp.md) serve it, and its screens are still to come.

CMS is the Centers for Medicare & Medicaid Services.

## Contents

- [Amounts](#amounts)
- [What the patient and Medicare pay](#what-the-patient-and-medicare-pay)
- [Step-by-step math](#step-by-step-math)
- [Several lines](#several-lines)
- [When something is missing](#when-something-is-missing)
- [Estimates as of an earlier date](#estimates-as-of-an-earlier-date)
- [As published on a date](#as-published-on-a-date)
- [Other dates](#other-dates)
- [Your own rate](#your-own-rate)
- [Charge review](#charge-review)
- [Checks](#checks)
- [What Medicare does not pay](#what-medicare-does-not-pay)
- [Related](#related)

## Amounts

| Amount | Meaning |
| --- | --- |
| Fee schedule amount | What CMS's fee schedule gives for the line, units included, before any reduction or cap |
| Allowed amount | What Medicare bases payment on, after reductions and, where CMS pays the lesser of the two, the charge |
| Estimated Medicare payment | Medicare's share, after sequestration |
| Estimated patient responsibility | Deductible and coinsurance |

Each is available, available both ways (deductible met, or not), or unavailable with a [reason code](reference/reason-codes.md). **An unavailable amount is never zero.** A zero is shown only where a verified rule says Medicare pays nothing. An amount marked _before edits_ could still change: the edits it names could not be evaluated.

These are estimates of published prices, not payments: Medicare decides those from the claim and the patient's history.

## What the patient and Medicare pay

```text
  Allowed amount
- deductible applied
- coinsurance (20 percent of the rest)
= Medicare payment before sequestration
- sequestration (2 percent of that)
= Estimated Medicare payment

  Estimated patient responsibility = deductible applied + coinsurance
```

The percentages, each year's deductible and the limit on insulin's coinsurance are dated and cited in `data/rules/policy.json`. Sequestration never changes what the patient owes. [Some drugs](payment-systems/part-b-drugs.md#payment-formula) have a lower coinsurance, a limit on it, or no deductible.

When you do not say how much of the deductible is left, both cases are shown. What you enter counts for its calendar year only. Across lines, each year's balance is drawn down by date of service, then in the order entered. Medicare uses the order in which it processes claims, which no estimate can know, so the order is labeled as assumed.

## Step-by-step math

Each step shows its formula, the same formula with the numbers, whether the result was rounded, and its rule. Each number leads to its source:

| Source            | Shows                                                 |
| ----------------- | ----------------------------------------------------- |
| A CMS file        | Dataset, release, file, row and field                 |
| Your entry        | Which input                                           |
| An earlier step   | Which step, and which line if another                 |
| Law or CMS notice | The document and the day it was read                  |
| A rule            | The [rule](reference/rule-coverage.md) that states it |
| A supplied rate   | Where you said it is from                             |

## Several lines

Lines entered together are priced together. A rule across lines links only those in the scope CMS documents, and each keeps its own date of service.

A total adds one kind of amount within one payment system and setting. It is unavailable, with subtotals instead, when:

- a line has no such amount;
- lines are estimated as of different dates; or
- some amounts are national and some local.

Beside each total or subtotal: how many lines it includes, and which it leaves out and why. If a line cannot be priced, the rest are, and shares that depend on the deductible are labeled _for priced lines only_.

## When something is missing

| Missing for the date of service | Effect |
| --- | --- |
| Code set, rates or place | No estimate for the line |
| Data for a reduction, or cost sharing | Only the amounts that depend on it are unavailable |
| Data for a check that changes no amount | None; the check is listed as skipped |

The dates that can be priced are worked out from the releases loaded. A gap between releases is shown as a gap.

## Estimates as of an earlier date

If data is missing for the date of service, Breaking B can offer an estimate with everything as of an earlier one: the latest that supports the full result, or else the fee schedule amount. It names the date first, and you choose. Newer data is never used for an older date.

Several lines share one date if any supports them all; otherwise each linked set has its own, and there is no total. A date you accepted is kept while its data is loaded, and never silently replaced.

It is not offered for prices the contractor sets, for a code or modifier known to be invalid on the date of service, or across a change of method this version cannot calculate. Across a calendar year, the deductible you entered no longer applies.

## As published on a date

A publication cutoff prices with what CMS had published by that day, whenever Breaking B loaded it, so a later correction is left out. The date of service still decides which release applies. A release without a publication date counts from the day Breaking B first saw it; if that is after the cutoff, the result says it was left out. A cutoff before the first release is refused. It shows what CMS had published, not what a contractor used on a claim.

## Other dates

A comparison prices the same lines on other dates, with the data the result used, as if each were the date of service. Supplied rates and reference dates are left out.

- **Two dates:** both allowed amounts, the difference, the percentage change of the first, and what changed in the math, such as a new release's published amount.
- **A date range** (at most ten years): an estimate from each day on which something it reads can change, such as a release starting or ending, a policy parameter, or a code added or ended. Days whose estimates are the same join into one span; a span with no estimate is a gap, with the reason. A range with more than 60 such days is refused.

## Your own rate

Where a rate is all that is missing, you can supply one. It replaces only the rate, every other rule still applies, and the result appears beside the default one, labeled. It is refused, with the reason, if the code is not valid on the date, if something else is missing too, such as a modifier or ZIP code, if its payment system, type, setting or state does not match the line, if rules it needs are missing, or if a rate found on the web cannot be traced to its page.

## Charge review

A submitted charge is compared with the fee schedule amount before any cap, after the reductions CMS makes to that amount, such as for an ambulance trip shared with other patients: below, equal, above, or not compared, with the reason. A line without a charge is priced as if the charge were at least that amount. A charge of zero is flagged and not used. The review never says a claim was paid wrongly.

## Checks

Each estimate lists the checks that apply to it as checked, partly checked or skipped, with reasons. What could change an amount is repeated in the attention list at the top, with a next step if there is one. [Rule coverage](reference/rule-coverage.md) lists what this version can check at all.

## What Medicare does not pay

Where a payment status means Medicare does not pay, the Medicare payment is a known $0 and patient responsibility is unavailable: nothing establishes what the provider may charge. If CMS publishes an amount for reference, it appears apart, and never in a total or comparison.

CMS's coverage indicator for a code is shown as general information. It changes no amount.

## Related

- [Known limitations](known-limitations.md)
- [Pricing engine](specification/pricing-engine.md)
- [Reason codes](reference/reason-codes.md)
- [Rule coverage](reference/rule-coverage.md)
