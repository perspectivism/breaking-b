# 0060: Change checks report instead of holding

- **Status:** Accepted
- **Date:** 2026-12-21
- **Affected scope:** ING-07, ING-13, ADM-04, ADM-06, OBS-01; the decision to keep or roll back is amended by [ADR 0072](0072-large-changes-are-a-note.md)

## Context and problem statement

Three checks compared each new release with the release in use before it: the share of rows added or removed, the share of amounts that move by more than a factor (extreme amounts), and the share that move by more than a percentage (amounts). Any of them over its limit held the release until an Admin approved it.

They held normal releases. CMS's quarterly physician fee schedule files are full files that grow during the year, and a new year's file adds thousands of rows to a quarter's. Each held release kept current prices out of use until an Admin looked, on a fresh install before anyone could. Holding cost every user current prices to guard against a file that reads but means something else, which these checks only sometimes detect.

The other checks find files that cannot be right, and they still hold: a damaged or empty file, a changed layout, values that cannot be read, dates that leave a gap or partly overlap, references to places the ZIP code file does not list, and amounts the published formula does not reproduce.

## Considered options

1. **Keep holding,** with wider limits.
2. **Report the three measurements with a severity, and hold only a file that cannot be right.**
3. **Option 2, and hold a release whose findings are critical.**

## Decision outcome

Chosen: option 2, decided by the maintainer.

- **Always pass:** the three checks record their measurement and a severity, and never hold a release.
- **Critical:** more than 50 percent of a table's rows removed, a fixed limit; or more amounts move by more than the extreme ratio than the extreme share allows. Admins get a notice and a webhook message, written in the transaction that publishes the release so that it is never in use without them, and the release counts as needing attention until an Admin chooses **Keep** or **Roll back** on the Releases screen, or a corrected revision of it is published.
- **Warning:** more rows removed than the row limit allows, or more amounts move by more than the large change than the large change share allows. The Releases screen shows it, and that nothing needs deciding; the Status page shows only what waits for an Admin. Breaking B has no daily digest, so a warning sends no message.
- **Info:** anything else, including any number of added rows. The Releases screen shows it.
- **Settings:** the publication bounds keep their names and defaults and now set the severities. Datasets whose amounts are known to move more have shares measured from Medicare's own files: hospital and surgical center rates and drug prices from one quarter to the next, and the hospital outpatient rule's addenda from one year to the next. Without them an ordinary new year asks for a decision. Automatic publication still decides whether a release waits for approval.
- **Metric:** `breakingb.validation.findings` counts critical and warning findings by dataset, check and severity.

A release held for its approval shows its findings before the Admin decides, and its hold states the critical ones; approving it is that decision, so no notice follows.

An earlier year loaded after a later one, with no release in use before it, is compared with the later release. The later year's added rows are then missing from the earlier one; they are not removals, so they count toward the critical limit only.

### Consequences

- Good: a normal release, including a fuller quarterly file or a new year, is in use at once.
- Good: an Admin sees how much each release changed, and the severity says what to look at first.
- Bad: a file whose columns shifted but still read, and whose values pass the formula and reference checks, prices until an Admin rolls it back. The critical notice is the safeguard; a rollback restores the release before it at once (ADM-04).
- Bad: a release that removes up to half of a table's rows is only a warning.

## Related

- [Data pipeline: checks](../data-pipeline.md#checks)
- [Runbook: validation failure](../runbooks/validation-failure.md)
- [Decision 0017: Notifications](0017-notifications.md)
