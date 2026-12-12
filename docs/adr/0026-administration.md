# 0026: Administration: setup gate, CPT permissions and uploads

- **Status:** Accepted
- **Date:** 2026-12-09
- **Affected scope:** ADM-01 to ADM-10, CPT-01 to CPT-06, CPT-09, CPT-10, IAM-06, ING-07, ING-17, ING-21, SEC-06; B8, B9, B10, B11, C1, C3

## Context and problem statement

Spec 2 asks for one administration in the web app, a first-run setup that must finish before anyone uses the application (ADM-10), and Current Procedural Terminology (CPT) content that each channel serves only while an Admin permits it, with permissions that fail closed (CPT-10). Several replicas of the application programming interface (API) answer requests, and ingestion runs as separate jobs. The spec leaves open how a replica learns of a change, what a refused CPT line looks like, what the archive keeps, what an upload looks like, and how notices reach webhooks.

## Considered options

- **Permissions read from the database on every request:** always current, but one more query on every price, search and Model Context Protocol (MCP) call.
- **Permissions held in memory by each replica, re-read within seconds:** no query on most requests; another replica sees a change a few seconds late.
- **A change pushed to every replica:** current at once, but needs a message channel the deployment does not otherwise have.

## Decision outcome

**Held in memory, re-read within 10 seconds, and at once on the replica that made the change.** A replica that cannot read the state keeps the last state it read; before its first read, it refuses CPT content and answers `503` where setup is checked.

- **Setup gate (ADM-10).** Until an Admin finishes setup, everything under `/api/v1` but `/api/v1/account` and `/api/v1/admin`, and `/mcp`, answers `503` with `/problems/setup-required`. Setup records the CPT mode, schedule and artificial intelligence (AI) choices once; later each changes on its own page.
- **Level I gate (CPT-10).** A price, explanation or required-inputs request with a Level I-shaped code or modifier, on a channel that does not serve CPT content, is refused with a field error for each such line; search leaves such codes out. This applies in every mode, so a code that only looks like a Level I code is refused too. The web app's token and development sign-in use the web channel; every other Representational State Transfer (REST) client uses the REST channel. MCP also needs the Admin's attestation for AI use on MCP (CPT-05).
- **Withdrawal.** A changed license text, a passed end date or an Admin's withdrawal stops CPT content at the next re-read, without a restart.
- **Archive.** With a license that covers a file, ingestion keeps the original and the filtered copy. The original serves archived-file downloads only while that channel is on; otherwise the filtered copy serves.
- **Removal (CPT-06).** The Admin's request is queued; the next `ingest` command deletes Level I rows and the originals that have a filtered copy, and publishes a new bundle, so every replica reloads without them.
- **Uploads (CPT-03).** A license end date, when the license states one, is entered once with the Upload-mode acceptance rather than with each file; each upload is recorded against that acceptance, so the same date applies. A comma-separated values (CSV) file with the columns `code,type,description`, at most 50 megabytes (MB) and 200,000 descriptions, read by a CSV library in memory and never stored as a file. The Admin converts the American Medical Association (AMA) file; Breaking B does not read AMA layouts, because none was verified. An optional license end date applies; there is no cutoff by year. Uploaded descriptions are searched and shown from C1, with Level I pricing.
- **Webhooks ([ADR 0017](0017-notifications.md)).** An address must be `https`, port 443, with no user name, and resolve only to public addresses, checked when connecting (SEC-06); no redirects or proxy. It is shown, audited and logged by its host only, and never exported. Delivery is at least once: a notice is sent again on each run until every webhook took it, or for a day. Notices from before the first webhook are not sent.
- **Source definitions (ING-17, ADM-05).** Moving a landing page saves and approves a new version in one Admin action and one transaction, on the official sites only. Any other edit, and each mapping pack, waits for an Admin to approve or reject it. An edit may re-verify terms (ING-20) but never mark files free of Level I content, which turns their filtering off; only a mapping pack can. Before deciding, an Admin can try a waiting definition on a held release that has its file: a `trial` command, which ingestion runs on the archived file through layout, rows and checks in staging, records as the command's outcome, and which changes nothing about the release.
- **Supplied files (ING-21).** An Admin may supply the Centers for Medicare & Medicaid Services (CMS) file only for a release held because its file could not be retrieved (`file` or `link`), never while its terms or license wait, and for a dataset whose files may hold Level I content only while a CPT license holds, since the file waits unfiltered (CPT-09). Ingestion reads the terms page again before using it. The api checks the signature and size, stores the file in `ops.release_import` with its checksum, and queues an `import` decision; ingestion checks it again, loads it like a download, records `supplied_by = import`, and deletes the stored copy. The database holds it so that the api needs no write access to the archive.
- **Roles (ADM-07, IAM-06).** Read from Microsoft Graph with the pod's workload identity and kept for 5 minutes. Without that identity, the Roles page says so and no one is warned. Microsoft documents the admin center's address and the path to an application's **Users and groups**, not a link to one application, so the page links `https://entra.microsoft.com` ([Manage users and groups assignment to an application](https://learn.microsoft.com/entra/identity/enterprise-apps/assign-user-or-group-access-portal), retrieved 2026-12-10), names the path, and shows the application ID to search for.

### Deferred

| Item | Why | Milestone |
| --- | --- | --- |
| The payment-modifier confirmation screen ([ADR 0021](0021-payment-modifiers.md)) | It lists the rules that read the manual, which do not exist yet | C3 ([ADR 0035](0035-physician-pricing-scope.md)) |
| Foundry mapping proposals (ADM-05) | Foundry is not connected yet | B10 |
| Searching and showing uploaded CPT descriptions, with "not priced by Medicare" for codes no CMS pricing file holds (CPT-03, DESC-01) | Whether CMS prices a Level I code is known only once the physician fee schedule loads; before that, the label would be wrong | C3 ([ADR 0035](0035-physician-pricing-scope.md)) |
| Web lookup (AI-04) | Its notice states the data terms and cost of the search backend ([ADR 0012](0012-foundry.md)); turning it on saves the notice's ID, and a new backend's ID turns it off until an Admin confirms again | B10 |
| Job counts on the status page (ADM-06) | Batch jobs do not exist yet | B9 |
| The no-Admin metric for the alert, and the runbook for restoring Admin access (IAM-06) | The warning banner is built; the alert and its runbook come with the dashboards | B11 |

### Consequences

- Good: no extra query on most requests, and no message channel.
- Good: an unknown state never serves CPT content.
- Bad: for up to 10 seconds after a change, another replica may still serve or refuse under the previous permission. A removal waits for the next `ingest` command.
- Bad: an Admin who holds an AMA file in another layout must convert it first.

## Related

- [ADR 0011: sign-in](0011-sign-in.md)
- [ADR 0017: notices and webhooks](0017-notifications.md)
- [ADR 0021: CPT payment modifiers](0021-payment-modifiers.md)
- [Data licensing](../data-licensing.md#cpt-content)
- [REST API: administration](../api.md#administration)
