# 0017: In-app notices and webhooks; no email

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** ING-07, ING-13, ADM-10, OBS-05; B2, B8

## Context and problem statement

Admins must hear about held releases and failures, without a stored secret.

## Considered options

1. In-app notices and webhooks
2. Email through Azure Communication Services with a managed identity: its email [retires on September 30, 2028](https://learn.microsoft.com/azure/communication-services/acs-retirement-and-breaking-changes-guide)

## Decision outcome

Option 1, chosen by the maintainer on 2026-12-08; email is deferred past R1.

- A webhook carries an event type, dataset, release, time and a link that needs sign-in. Never prices, people, uploads or license text.
- An Admin registers its address: public HTTPS only, with the same address checks as fetched pages (SEC-06), and no redirects.
- **The address is the only credential.** Many chat services put a secret in it, so it is written once, shown masked, and left out of logs, audit values and settings export.

Webhooks report events about data and operation only. Batch jobs still have none (API-04).

### Consequences

- Good: works with chat and paging tools, and needs no mail service.
- Bad: an Admin who uses neither must open the app to see a notice.
- Bad: a webhook address is secret-like and sits in the database, the one exception to "no stored secrets".

## Related

- [Operations](../specification/operations.md)
