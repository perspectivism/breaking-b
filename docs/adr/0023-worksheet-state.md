# 0023: Worksheet state, drafts and accounts in the browser

- **Status:** Accepted; partly superseded by [ADR 0071](0071-no-undo.md)
- **Date:** 2026-12-09
- **Affected scope:** WS-04, WS-05, WS-07, DSN-09; B7, B8

## Context and problem statement

The worksheet keeps edits, undo history, the last priced inputs and a draft that survives a refresh (WS-07). A draft must stay with the account that saved it, sign-out in one tab must clear the others, and a draft is never kept for upload-marked input. The browser needs to know who is signed in: with development sign-in (IAM-07) it cannot tell, and from B8 the Microsoft Authentication Library (MSAL) knows the account in the browser. Field rules must also match the server's (DSN-09).

## Considered options

- **Who is signed in:** ask the server (`GET /api/v1/account`); or read it in the browser from MSAL only
- **State:** one immutable worksheet value with undo and redo stacks of whole values; or a log of edits replayed
- **Field rules:** a definition both sides read; or rules written twice and kept in step by tests

## Decision outcome

- **The server says who is signed in.** `GET /api/v1/account` returns the caller's object ID and roles, for development sign-in and Entra alike, so the draft rules have one code path. MSAL in B8 signs in and out; this endpoint still names the account.
- **Whole values.** Each edit makes a new worksheet value; undo and redo move between them. The estimate is current only when the value equals the one last priced, so **Restore last priced inputs**, and an edit back to that state, need no request. Markers compare each field with its last priced value. History lives in page memory.
- **A code change clears the inputs tied to the code** (modifiers, units, rental month, patients, charge and a supplied rate) in the same edit, so one undo restores them. Date, location, setting and session stay.
- **Drafts** go to the tab's session storage as `{account, savedAt, worksheet}`, holding inputs only. A draft is restored only for the same account and only if saved after the last sign-out marker; otherwise it is deleted. Sign-out deletes the draft and writes the marker, a time, to local storage; other tabs hear it through the `storage` event, and a tab shown again from the back/forward cache checks it first.
- **One field definition.** `data/rules/input-shapes.json` holds each field's pattern, bounds and messages. The server embeds it; `make docs` generates the browser's copy, and `make lint` fails if it is stale. Procedure codes are five letters or digits, as Healthcare Common Procedure Coding System (HCPCS) codes are, so a synthetic test code is refused.

### Consequences

- Good: undo, restore and markers are comparisons of plain values, testable without a browser.
- Good: the Representational State Transfer (REST) application programming interface (API), the Model Context Protocol (MCP) server and the worksheet give the same message for the same field.
- Bad: one request at start-up to learn the account. It is small and needed anyway for roles.
- Bad: until B8, development sign-in has no real sign-out; **Sign out** clears the browser's state and **Sign in** asks the server again, once for every tab, since it has one person. With Entra each tab signs in for itself, [without a button where Microsoft allows it](../security/access-control.md#sign-in).

## Related

- [ADR 0011: sign-in](0011-sign-in.md)
- [ADR 0013: user interface](0013-user-interface.md)
- [ADR 0071: no undo on the worksheet](0071-no-undo.md)
- [Threat model](../security/threat-model.md)
