# 0071: The worksheet has no undo

- **Status:** Accepted
- **Date:** 2026-12-25
- **Affected scope:** WS-04, WS-07; replaces the undo and redo of [ADR 0023](0023-worksheet-state.md) and the buttons under the lines of [ADR 0063](0063-simple-first-use.md)

## Context and problem statement

Under the lines stood **Undo**, **Redo** and **Restore last priced inputs**, and above them a note with an **Undo** of its own for each removed line, kept until the next price. All four took an edit back in slightly different ways, and none of the names said how. A claim is short: a removed line is one code, a few modifiers and a date.

## Considered options

1. **Keep them,** always in place and dimmed while they have nothing to do.
2. **Keep the notes only,** gone after a few seconds. Someone who needs one may miss it (Web Content Accessibility Guidelines success criterion 2.2.1).
3. **Remove them all.** An edit is taken back by entering the value again.

## Decision outcome

Option 3, decided by the maintainer.

- **Add a line** is the only button under the lines.
- **What changed stays visible:** an edited field shows **Changed** and a new line **Added** until the claim is repriced, and changing a value back makes the estimate current again with no request.
- **New claim keeps its Undo,** because one press there clears a whole claim.
- **Removing the last line ends the estimate,** since it would be of nothing on screen; a line added then starts afresh. The patient's settings stay, and **New claim** clears them.

### Consequences

- Good: one button where there were four and a list of notes, and nothing to learn.
- Bad: a line removed by mistake, and the inputs a changed code clears, are typed again.

## Related

- [ADR 0023: worksheet state](0023-worksheet-state.md)
- [ADR 0063: simple first use](0063-simple-first-use.md)
- [Pricing explanations](../pricing-explanations.md)
