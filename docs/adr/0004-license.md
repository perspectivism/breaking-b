# 0004: AGPL-3.0-only, with dual licensing

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** LIC-01, LIC-02, LIC-07, LIC-08; B1, B13, F1

## Context and problem statement

Breaking B is open source and usually runs as a network service. Its license must keep hosted modifications open, and leave the maintainer free to offer other terms. Spec 2 LIC-01 makes the choice; this records it.

## Considered options

1. GNU Affero General Public License (AGPL), version 3 only, with dual licensing
2. The GNU General Public License: does not reach modified versions offered over a network
3. A permissive license (MIT or Apache-2.0): lets anyone close a fork
4. AGPL version 3 or later: lets a future license text apply without the maintainer's decision

## Decision outcome

Option 1. `LICENSE` holds the text; `NOTICE` holds the copyright and version choice. The identifier `AGPL-3.0-only` goes in package metadata and image labels.

The maintainer may also offer separate commercial terms for releases the maintainer publishes, within the rights the maintainer owns or can sublicense. That depends on two things:

- Outside contributors accept a contributor agreement that permits sublicensing (LIC-02).
- Dependencies use only the licenses LIC-08 allows; any other needs an approved decision record.

Published releases keep their AGPL grant. Third-party terms, and those of Current Procedural Terminology (CPT), are unaffected. No commercial text or pricing goes in the repository.

### Consequences

- Good: anyone can use, change and host Breaking B, and users of a modified service can get its source.
- Bad: some organizations avoid the AGPL, and the agreement adds a step for contributors.
- Bad: operators who change the code must publish a source link; the About page supports that (LIC-07).

## Related

- [Security and licensing architecture](../specification/security.md#licensing)
- [Spec 2, licensing](../../specs/02-application/spec.md#17-licensing)
