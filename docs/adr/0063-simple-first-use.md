# 0063: Simple first use

- **Status:** Accepted
- **Date:** 2026-12-22
- **Affected scope:** ADM-04, ADM-10, CPT-04, CPT-10, DSN-01, DSN-09, SRCH-01, WS-01, WS-07

[ADR 0064](0064-claim-first-design.md) later changed the setup page, the place of the theme switch and the guide on the worksheet.

## Context and problem statement

A walk through the web app as a new Admin and as a medical biller found it hard to use:

- Setup took five steps, then opened a Licenses page that showed every license's full text, with a box for each statement.
- After setup, the CPT content was served nowhere until an Admin found the channel boxes.
- The screens were linked only from the footer.
- Code search sat in the header of every screen.
- Error messages appeared while a field was still being typed.
- A removed line stayed in the table.
- Each line showed every reference fact at once.
- The worksheet said nothing about how to use it.
- Releases offered Approve for holds that ingestion refuses to approve.

## Considered options

1. **Keep the screens** and add help text.
2. **Make the common path short:** fewer steps, defaults that work, reference detail on request, and feedback where the person acted.
3. **Approve all:** one action that accepts every license and approves every held release.

## Decision outcome

Option 2. Option 3 was rejected: each held release is held for its own reason, and a release held for a license is released by accepting that license.

- **Setup has two steps** (ADM-10).
  - Licenses: each license's text is folded, and one **I accept** box accepts the license and confirms the statements listed beside it. **Accept all** ticks every box, and none is ticked to begin with (CPT-04).
  - Options: the defaults in a list, with the fields folded under **Change defaults**.
  - **Finish setup** saves the CPT license with the options, or nothing. It then accepts the other licenses and opens the worksheet. A bar above every screen shows how far the load of Medicare's files is ([ADR 0065](0065-first-load.md)).
  - The CPT content page keeps a box per statement, and the choice of your own AMA file.
- **CPT content shows in the web app by default** once its license is ticked, in setup or on the Licenses page. The other channels stay off until an Admin turns them on (CPT-10). [ADR 0067](0067-consistent-cpt-access.md) replaces this: the channels start selected for the Admin to review.
- **The screens are in the header**, with the current one marked. About, Glossary and the theme switch are in the footer (DSN-01).
- **Search is on the worksheet**, above the lines it adds to (SRCH-01).
- **How to price** heads the worksheet in four steps. It is open when the worksheet opens empty, and Help repeats it (WS-01).
- **The buttons under the lines never move.** **Add a line**, **Undo** and **Redo** are always there, and **Restore last priced inputs** once there is an estimate, each dimmed while it has nothing to do. Showing them only when they applied moved the others under the pointer, so a steady press landed on the wrong one (WS-07). [ADR 0071](0071-no-undo.md) removes all but **Add a line**.
- **Lines are quiet while typing**: no error and no field moves until the person leaves the field or prices (DSN-09).
- **The deductible shows once a line has a date**, so it does not appear only after the first price.
- **A removed line leaves the table.** A note under the lines offers it back until the next price; a blank line leaves none (WS-07). [ADR 0071](0071-no-undo.md) removes the note.
- **Each line folds its coverage and coding edits.** **Not covered**, the available pricing dates and what the modifiers and units mean stay in view.
- **Releases offer Approve only for holds that approval releases** (ADM-04). A license hold links to the Licenses page, and each action reports in its own card.

### Consequences

- Good: a new instance goes from sign-in to pricing in two steps, with its data loading in view. The worksheet explains itself, and reference detail is one click away.
- Bad: accepting with one box puts the statements beside the box rather than on boxes of their own. Each acceptance still records every statement confirmed. A setup whose second request fails, accepting the licenses other than CPT, is finished without them, and the bar says so.
