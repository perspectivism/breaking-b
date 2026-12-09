# 0013: Interface styling and charts without libraries

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** DSN-01 to DSN-09, RESP-01 to RESP-05, A11Y-01, SEC-07; B1, B7, B9, G1

## Context and problem statement

The interface is Angular with one set of design tokens, two themes and three simple charts. It must be accessible and work under a strict Content Security Policy (CSP).

## Considered options

- **Styling:** component styles with tokens; Tailwind
- **Tables:** semantic tables; a data-grid library
- **Charts:** drawn in Angular templates; Chart.js; ECharts

## Decision outcome

- **Direction:** the "calm ledger" in [Visual direction](../specification/user-interface.md#visual-direction).
- **Styling:** component-scoped Sassy Cascading Style Sheets with tokens as custom properties, and native controls. Angular Material or its Component Dev Kit only where it saves real keyboard work, such as the date picker. Tailwind would define the tokens a second time and put styling in templates, where Stylelint cannot check it.
- **Tables:** HyperText Markup Language tables, paged on the server. A data grid adds scrolling and editing nobody asked for, and makes screen readers harder to support.
- **Charts:** no library. The three charts (bars, one stacked bar and a step line) are Scalable Vector Graphics in Angular templates. They take their colors from the same tokens, put labels in real text and need no inline script or canvas. Chart.js and ECharts are much larger than the need; canvas charts would also need a separate accessible version.
- **CSP:** scripts and styles from the application's own origin, plus the one inline script that sets the theme before the page draws and the styles Angular adds, all carrying a nonce the server makes for each page load. Angular puts the nonce on the inline script itself, so a hash would never match.

### Consequences

- Good: few dependencies, and one place for every color.
- Bad: chart scales and keyboard focus are ours to write and test.
- A fourth kind of chart would reopen this decision.

## Related

- [User interface](../specification/user-interface.md)
