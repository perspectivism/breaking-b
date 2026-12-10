# 0024: Charts drawn by the web app's own templates

- **Status:** Accepted
- **Date:** 2026-12-09
- **Affected scope:** DSN-08, EXP-07, SEC-07, RESP-01; B7, B9

## Context and problem statement

The web app draws three kinds of chart (DSN-08): the Medicare and patient breakdown bar, the history step chart for a date range (EXP-07), and status counts on the batch and reconciliation summaries (B9). Each shows numbers that are also written as text or a table, must be readable at 320 px (RESP-01), must use the status colors with text labels (DSN-06), and must work under the Content Security Policy (CSP), which allows no inline style attributes and no script from elsewhere (SEC-07). DSN-08 asks for the charting library to be chosen by an architecture decision record (ADR).

## Considered options

- **No library:** HyperText Markup Language (HTML) elements and inline Scalable Vector Graphics (SVG) written in Angular templates, sized from the data
- **A general charting library** that renders to a canvas or SVG

## Decision outcome

**No library.** The charts are simple: one stacked bar, one step line, a few bars. Each is an Angular component:

- **Breakdown bar and status counts:** rows of HTML elements whose widths are set through Angular style bindings. Angular sets them through the Cascading Style Sheets (CSS) Object Model, which the CSP permits; the browser tests check that no CSP violation is reported. The breakdown bar's segments differ by fill pattern as well as color, and its amounts are written beside it; each status count is labeled and written as text, and those that filter the results table are buttons. The bars are hidden from assistive technology.
- **Step chart:** inline SVG whose geometry is element attributes (`x`, `y`, `width`, `points`), not styles, with colors from the design tokens.

Amended 2026-12-10 (B9): status counts were first planned as SVG; they are bars like the breakdown bar, because each is a row with a label and a count that can also be a button.

### Consequences

- Good: no third-party code or styles to allow in the CSP, no added dependency to keep current, and the same tokens and test tools as the rest of the app.
- Good: each chart's data is the same response the text and table show, so they cannot disagree.
- Bad: axes, ticks and layout are written by hand. The charts are few and fixed, so this stays small; a new chart type that needs more is a new decision.

## Related

- [ADR 0013: user interface](0013-user-interface.md)
- [Pricing explanations: reading the result](../pricing-explanations.md#reading-the-result)
