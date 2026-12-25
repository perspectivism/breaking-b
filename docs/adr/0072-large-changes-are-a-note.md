# 0072: Large changes are a note, not a decision

- **Status:** Accepted
- **Date:** 2026-12-25
- **Affected scope:** ING-13, ADM-04, ADM-06; amends [ADR 0060](0060-change-checks-report.md)

## Context and problem statement

[ADR 0060](0060-change-checks-report.md) publishes a release that changed far more than usual and asks an Admin to **Keep** it or roll it back. An Admin read that as a file on hold. The question had no useful answer either: keeping changed nothing, and the screen gave two counts but no amount to compare with Medicare's file.

## Considered options

1. **Keep the question,** worded better. It still asks for a decision that changes nothing.
2. **Say nothing** and leave the release in the list. A file read wrong would price until someone noticed.
3. **A note that can be dismissed,** with the biggest changes and where to check them.

## Decision outcome

Option 3, decided by the maintainer.

- **The note says that the release is in use and nothing is on hold.** It is information, not a warning, and no count of problems includes it.
- **It shows what changed:** the ten amounts that moved the most dollars among those beyond the extreme ratio, one for each code or group, before and now, with a link to the publisher's page. They are worked out when the release is opened, compared as the checks compare them, so nothing more is stored. Where the checks warn that many rows are gone, it says how many and names the first ten. A release compared with a later one, as when no earlier one is loaded, says so and shows its own amounts first, so a rate that rose never reads as one that fell.
- **Dismiss this note** takes effect at once for every Admin. The API's action keeps its name, `keep`. **Roll back** stays, before and after.
- **How it was checked** and the file's checksum are folded under **Technical details**.
- **Licensed codes:** amounts of Current Procedural Terminology (CPT) codes are listed only where the web app shows those codes, and the list says when it leaves some out. Dental codes are never listed.
- A release that a failed check or a setting holds is still held, and still says so.

### Consequences

- Good: an Admin who does nothing has missed nothing, and one who looks can check real amounts in a minute.
- Bad: a release read wrong prices until someone rolls it back, as under ADR 0060.

## Related

- [ADR 0060: change checks report instead of holding](0060-change-checks-report.md)
- [Data pipeline: checks](../data-pipeline.md#checks)
- [Runbook: validation failure](../runbooks/validation-failure.md)
