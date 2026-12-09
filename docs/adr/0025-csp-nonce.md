# 0025: A nonce for each page load in the Content Security Policy

- **Status:** Accepted
- **Date:** 2026-12-09
- **Affected scope:** SEC-07, DSN-01; B7

## Context and problem statement

This record supersedes the Content Security Policy (CSP) decision in [ADR 0013](0013-user-interface.md), which allowed one inline script, the one that sets the theme before the page draws (DSN-01), by its hash. Building the web app showed that this cannot work: Angular adds a `nonce` attribute to that script and adds inline styles of its own, so the page needs a policy that allows both without allowing other inline code (SEC-07).

## Considered options

- **Hash of the theme script:** the hash covers the script's text, but Angular's inline styles change with each build and component, so each would need its own hash.
- **A nonce for each page load:** the server makes a random value for every response of the page and allows only scripts and styles that carry it.
- **`'unsafe-inline'` for styles:** simple, but allows any injected style.

## Decision outcome

**A nonce for each page load.** The page's `app-root` carries a placeholder as `ngCspNonce`; the server replaces it with 16 random bytes in Base64 on every response and sends the same value in the policy's `script-src` and `style-src`, beside `'self'`. Angular gives the nonce to the theme script and to the styles it adds. The page is never cached, so a nonce is never reused. Every other response keeps the locked-down policy (`default-src 'none'; frame-ancestors 'none'`).

### Consequences

- Good: no inline script or style runs unless the server issued it for this load; injected markup cannot carry the nonce.
- Good: builds need no hash updates.
- Bad: the page cannot be cached and must pass through the application, not a static file host.

## Related

- [ADR 0013: user interface](0013-user-interface.md)
- [Threat model](../security/threat-model.md)
