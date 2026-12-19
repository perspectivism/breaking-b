# 0056: The cut in a surgical center procedure's payment beside a pass-through device

- **Status:** Accepted
- **Date:** 2026-12-18
- **Affected scope:** PS-08, ENG-03, ENG-11, ING-04, ING-20, CPT-09; F1

## Context and problem statement

An ambulatory surgical center (ASC) is paid on its own for a pass-through device, and less for the procedure the device is used in. The Centers for Medicare & Medicaid Services (CMS) lists the share removed for each device and procedure in a code pair file. Breaking B only warned that the cut was not taken ([decision 0054](0054-asc-2027.md)), though it can remove up to 91 percent of the payment.

The file's column is headed "Procedure Percent Multiplier", which could mean the share paid or the share removed.

## Considered options

1. **Keep the warning.**
2. **Compute the cut** from addendum FF's device portion, which the addenda already have.
3. **Load CMS's code pair file** and take the cut it gives.

## Decision outcome

Chosen: option 3. Addendum FF does not say which devices go with a procedure, and many pairs have no cut.

- **The share is removed, not paid.** The manual's example pays 0.992 for a multiplier of 0.008 (chapter 14, 40.7). Every share above zero in the January 2026 file also equals the procedure's device portion in addendum FF divided by its rate in addendum AA.
- **A year's files are parts of one whole.** January's file has the year's pairs; a later quarter's adds some, and a quarter without any has no file. Breaking B uses a year's pairs only when every file CMS lists for it is loaded. Each pair applies on the dates its row gives.
- **Matching** follows the manual: the same center and day; for a device that fits several procedures, the first pair in the file's order; one pair for each unit of a device, and each pair once.
- **Order.** The cut is in the payment rate, so it comes before the lesser of the charge and the rate, and before the multiple procedure discount.
- **Where the manual is silent.** A procedure billed twice is cut once for a device, in one of the two: the multiple procedure discount ranks each unit, so the whole one is paid in full. Every cut of a line is taken from the same unit. Two devices used in one procedure are two pairs, each cut taken from the full rate, and together they remove no more than that one procedure's payment.
- **Without a file for the date,** the warning stays. CMS has not listed one for 2027.

### Consequences

- Good: a 2026 estimate no longer overstates a procedure beside a listed device, and the cut is a step in the math.
- Bad: the pairs are licensed content, so an installation without the license keeps the warning.
- Bad: a device on another claim for the same day is not seen; Medicare's contractors look there.
- Bad: no contractor's worked amount was found to compare the result with.

## Related

- [ASC payment system](../payment-systems/asc.md#pass-through-devices)
- [Decision 0038: ASC pricing](0038-asc-pricing.md)
- [Decision 0054: ASC payment in 2027](0054-asc-2027.md)
