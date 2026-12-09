# 0025: A nonce for each page load in the Content Security Policy

- **Status:** Accepted
- **Date:** 2026-12-09
- **Affected scope:** SEC-07, DSN-01; B7

## Context and problem statement

This record supersedes the Content Security Policy (CSP) decision in architecture decision record (ADR) [0013](0013-user-interface.md), which allowed one inline script, the one that sets the theme before the page draws (DSN-01), by its hash. Building the web app showed that this cannot work: Angular adds a `nonce` attribute to that script and adds inline styles of its own, so the page needs a policy that allows both without allowing other inline code (SEC-07).

## Considered options

- **Hash of the theme script:** the hash covers the script's text, but Angular's inline styles change with each build and component, so each would need its own hash.
- **A nonce for each page load:** the server makes a random value for every response of the page and allows only scripts and styles that carry it.
- **`'unsafe-inline'` for styles:** simple, but allows any injected style.

## Decision outcome

**A nonce for each page load.** The page's `app-root` carries a placeholder as `ngCspNonce`; the server replaces it with 16 random bytes in Base64 on every response and sends the same value in the policy's `script-src` and `style-src`, beside `'self'`. Angular gives the nonce to the theme script and to the styles it adds. The page is sent with `Cache-Control: no-cache`, so the browser revalidates it on every load and each load gets a new nonce; the hashed script and style bundles it loads cache normally, as the application shell does under API-03. Every other response keeps the locked-down policy (`default-src 'none'; frame-ancestors 'none'`).

### Consequences

- Good: no inline script or style runs unless the server issued it for this load; injected markup cannot carry the nonce.
- Good: builds need no hash updates.
- Bad: the page itself is fetched from the application on every load, not from a cache or a static file host.

### Status of ADR 0013

ADR 0013 records several user interface decisions and this record replaces only its CSP decision. [ARC-04](../../specs/02-application/spec.md#18-architecture) lists the statuses Proposed, Accepted and Superseded by a linked ADR; a record replaced in part is read here as Accepted with the superseded part linked, so ADR 0013 shows "Accepted; partly superseded by ADR 0025" and keeps its other decisions in force.

## Related

- [ADR 0013: user interface](0013-user-interface.md)
- [Threat model](../security/threat-model.md)
