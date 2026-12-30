# 0064: Claim-first design

- **Status:** Accepted
- **Date:** 2026-12-23
- **Affected scope:** ADM-10, API-01, CPT-04, DSN-01, DSN-02, DSN-03, DSN-07, EXP-01, EXP-03, EXP-10, PS-06, RES-06, WS-01, WS-07, WS-08, WS-09

## Context and problem statement

The maintainer used the web app as a biller would and found it correct but hard to use:

- No Medicare amount showed until the whole claim was priced, so it did not help decide what to charge.
- The ZIP code was labeled optional, though where a service is given sets most rates. Without one, the estimate used national rates.
- **Price** did nothing visible when nothing was entered, and looked like every other button.
- Every fact about a line showed at once.
- The theme switch was in the footer, menus moved sideways between screens, and long pages had no way back to the top.
- Setup took two steps and a box before anyone could price.

## Considered options

1. **Keep the ledger layout** and fix each point in place.
2. **Design around the claim:** its lines as cards with Medicare's rate on each, and one panel with the main button.

For the rate on a line:

1. **A lookup of published amounts**, separate from pricing.
2. **The pricing engine**, asked for every line together as the person types.

## Decision outcome

Option 2 of each.

- **The rate comes from the engine**, through `POST /api/v1/price?preview=true`, so a line never shows an amount its estimate would not use. One request covers all the lines and is sent a moment after the last change.
- **The web app requires a ZIP code**, or something that stands in for it, before it prices. A first version could also price at national rates or by state; both were removed on 2026-12-30, since a biller always has the ZIP code, equipment has no national rate, and a state alone prices only some of it. The REST API and MCP keep location optional, since their callers read the labels.
- **One main button a screen.** On the worksheet it is in a panel that stays in view.
- **No sum across payment systems** in the panel, as in the estimate (ENG-09).
- **Setup opens with one button**, **Accept all and start pricing**. ADR 0063 rejected an action that also approves held releases, and that still holds: this one accepts licenses only. Each license's text and statements are folded above it, and nothing is accepted until it is pressed.
- **The system's own font**, so no font files are shipped.
- **The math is what a biller checks** (EXP-01): one equation for each change to the amount, and who pays. The engine's own steps, 22 for a hospital line, are one click further, and what the API, MCP and copies carry stays complete.
- **One question instead of several look-alike estimates.** Where the claim does not say the place of service or the clinician's status, the estimate asks once and each answer prices again (RES-06). The amounts for every answer stay, folded, so nothing is assumed.
- **What a code asks about the clinician comes under the lines**, so typing a code moves nothing above it (DSN-09).
- **Only a hospital or area CMS lists is priced with** (PS-06): text of the right shape that CMS's list does not have is refused where that list is loaded.
- **Reference facts fold away** under **About this code** and **What this estimate assumes**. What a line needs, or cannot do, stays in view.

### Consequences

- Good: a biller sees Medicare's rate beside the charge while entering the line, and always knows the next step.
- Bad: typing sends more pricing requests, which count toward the limit per person. They are delayed, combined and never sent for the charge alone.
- Bad: accepting every license takes one press, so the statements must be opened to be read. The button's text and the sentence under it say what pressing it does.

## Related

- [ADR 0063: Simple first use](0063-simple-first-use.md)
- [User interface](../specification/user-interface.md)
