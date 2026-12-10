# 0028: Reviewing flagged claims on the job page

- **Status:** Accepted
- **Date:** 2026-12-10
- **Affected scope:** BULK-01, EDI-01, EDI-07, EXP-09, WS-05; B9

## Context and problem statement

BULK-01 and EDI-01 let the user review and edit flagged claims "as worksheets" before **Price all**, and EXP-09 asks that each edited field keep its original value. A worksheet prices on request and keeps its values in page memory (WS-07), while review edits must be saved to the job's pending inputs as they are made. A worksheet also offers inputs that architecture decision record (ADR) [0009](0009-upload-privacy.md) does not keep, such as a supplied rate.

A line can be flagged because pricing needs a value no file carries: the rental month of a capped rental, or the number of patients on a shared ambulance trip. Review must be able to supply it.

## Considered options

1. **Edit each flagged claim in a table on the job page.** The table holds the fields the job keeps, plus the pricing choices a line of the claim is flagged for or already has. Saving runs the same required-inputs check as a worksheet and stores the result.
2. **Open each flagged claim in the full worksheet, then save it back.** Needs a second save path from the worksheet, and shows inputs the job cannot keep.

## Decision outcome

**Option 1.** Review shows a claim's lines with code, modifiers, units, date of service, ZIP code, state and charge, and asks for the rental month or patients only where a line needs one or has one. Both are pricing choices the user adds, which ADR 0009 keeps; they are never read from a file and are not upload-marked. The place of service stays as read. A line keeps its original values only while its values differ from them, so a line sent back unchanged is not marked **Edited before pricing**. Whether a line still needs a value is decided by the pricing engine: for example, a month modifier gives the rental month, and a state alone prices equipment only where the state has no rural amount and no former bidding area.

A claim in the results still opens as a worksheet, upload-marked (WS-05).

### Consequences

- Good: an edit is checked and saved in one step, and review asks only for what the job can keep.
- Bad: review cannot show a line's amount before **Price all**; the user opens the claim from the results for that.
- Bad: participation, the deductible and the session are not offered in review yet; lines are priced with the same defaults and labels as a worksheet without them.

## Related

- [ADR 0009: What is kept from uploads](0009-upload-privacy.md)
- [ADR 0027: Where an 837P line is priced](0027-claim-locations.md)
- [Bulk pricing and EDI](../bulk-and-edi.md#review)
