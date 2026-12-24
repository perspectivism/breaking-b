# Accessibility

Breaking B's web app targets the Web Content Accessibility Guidelines (WCAG) 2.2 at level AA. This page says what is built for it, what the tests check, and what is not yet reviewed. Automated checks are evidence toward conformance, not proof, and Breaking B claims neither conformance nor certification.

## Contents

- [Status](#status)
- [Automated checks](#automated-checks)
- [Keyboard](#keyboard)
- [Screen readers](#screen-readers)
- [Seeing and reading](#seeing-and-reading)
- [Touch and small screens](#touch-and-small-screens)
- [Related](#related)

## Status

| Check | State |
| --- | --- |
| Automated axe checks on every screen, both themes, four widths | Pass locally; run in continuous integration (CI) on every pull request and every push to `main` |
| Keyboard-only estimate, from search to the math | Tested |
| Lighthouse accessibility score of the worksheet | 100 locally; checked in CI |
| Manual review against each WCAG 2.2 AA success criterion, with a screen reader | Not done yet; planned before the first release |

Until the manual review is recorded here, the README lists accessibility as **Planned**.

## Automated checks

The browser tests in `tests/BreakingB.Web.Tests` run [axe](https://github.com/dequelabs/axe-core) with the WCAG 2.0, 2.1 and 2.2 A and AA rules on every screen: the worksheet empty and priced, the result with the math, evidence, checks and charge review open, Compare dates with its step chart, **Paste rows**, the Medicare data page, the bulk jobs list and a job in review and complete, approving an agent's web lookup, connecting an AI assistant, About, the glossary and the not-found page. Each runs at 320, 375, 768 and 1280 Cascading Style Sheets (CSS) pixels, most in both the light and the dark theme, and fails on any violation or on sideways scrolling. `scripts/build/contrast.test.mjs` checks every color token pair for WCAG contrast in both themes.

## Keyboard

- Every control is built to work from the keyboard, in reading order. A test prices an estimate and opens a glossary term, the math and **Compare dates** using only keys, reaching every control with Tab.
- **Skip to content** is the first stop on every page.
- Shortcuts, listed in **Help** (<kbd>?</kbd>): <kbd>/</kbd> moves to search; <kbd>Ctrl</kbd> or <kbd>Cmd</kbd> + <kbd>Enter</kbd> prices or reprices; while **New claim**'s **Undo** shows, <kbd>Ctrl</kbd> or <kbd>Cmd</kbd> + <kbd>Z</kbd> outside a text field or dialog is that **Undo**; in a field it stays the browser's own undo.
- When the page moves by itself, as when an estimate arrives or a step moves to a field, a second press of the pointer within half a second, at the same spot and on something other than what the first press was on, does nothing, so a double click or a quick second tap never lands on what moved under it. A click from a key is never taken for such a press, and a held key repeats no button.
- **Remove** moves focus to the **Remove** of the line that took its place, else the line before, else **Add a line**, scrolling only when it is out of view; screen readers hear the line, its code and how many lines are left. A removed line's **Undo** puts it back between the lines it was between, says so, and moves focus to the next removal note's **Undo**, placed where the pressed one was (each note starts with its **Undo**), while one remains, else to the line's code. A line copied or added from search is said too, at once or within about a second when the server is slow, and the fields it has when they are known; search shows what it added in its empty field, and **Duplicate** pressed by key brings the copy's start into view when none of it shows; however it is pressed, a note over the button says for a moment which line the copy is. The **Undo** and **Redo** under the lines say each line they take away or bring back, or the fields they change, and stay where they were on screen when lines above them come or go. The buttons under the lines are always there, dimmed while they have nothing to do, so none takes another's place. **Restore last priced inputs** says so and leaves focus on **Undo**.
- On the CPT content page, **Withdraw** takes the place of **Allow**, so for half a second after an AI use is allowed a press of the pointer there does nothing.
- A second press within half a second does nothing for **New claim**, **Remove**, **Duplicate** and **Restore last priced inputs** when it is on the button just pressed, or on the one focus moved to by a key or by the pointer at the same spot; a press anywhere else acts. After a removal note's **Undo**, the notes keep their height until a press elsewhere has acted, so that press lands on what was under it; a key that moves focus out of the notes ends the hold at once. For a removal note's **Undo**, placed under the pointer on purpose, the hold is 300 ms, so steady presses each bring a line back.
- **Price claim** with nothing to price, or with a field wrong, says so beside the button and moves focus to where it is put right. The panel that holds it lies along the bottom of a narrow window; whatever focus moves to is brought clear of it.
- Each line's Medicare rate is a labeled group. It is not announced as it changes, so typing stays quiet.
- **Back to top** moves focus to the start of the page's content. Smooth scrolling and every animation are off when the system asks for reduced motion.
- **Price claim**, the shortcut, and the estimate's own **Reprice** and provisional-estimate buttons move focus to the **Estimate** heading once the estimate arrives, and bring it into view. A cancel or a failed request moves nothing.
- In search, Up and Down move through the results, Enter adds a code and Escape closes the list. The modifier field's list works the same way, and Enter adds or removes the modifier.
- A glossary term opens its popover when it gets keyboard focus; Escape closes it. Nothing opens on hover.
- Selecting a number in the math shows its evidence in the **Evidence** panel, and the panel's link moves focus back to the number.

## Screen readers

- Fields that appear because a code needs them, such as the charge, are announced as they appear, each with **Why am I being asked this?**
- Search results, pricing progress, data loads, exports and copies report through status messages.
- Each chart has a text alternative with every value, and the same numbers in a table beside it.
- Each math value's button names the value and describes its source.

## Seeing and reading

- The color tokens for text, control boundaries and icons meet WCAG AA contrast in both themes, which follow the system setting or the theme button in the header.
- Each status pairs its color with an icon and a word; no status depends on color alone, or on telling red from green. Amounts are never colored as good or bad.
- With reduced motion requested, nothing animates; a test checks that no transition or animation runs.
- Content reflows down to 320 CSS pixels without sideways scrolling; wide tables scroll inside their own labeled region.

## Touch and small screens

- Tap targets are at least 24 by 24 CSS pixels (axe checks WCAG 2.5.8).
- Glossary popovers and field explanations open by tap.
- The [documentation screenshots](screenshots/manifest.yaml) include the result at phone width.

## Related

- [Development: build, test and lint](development.md#build-test-and-lint)
- [Pricing explanations](pricing-explanations.md)
- [Testing strategy](specification/testing.md)
