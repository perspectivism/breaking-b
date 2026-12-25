# Validation failure

**Alert** `ValidationFailure`, warning: a release failed one of its [checks](../data-pipeline.md#checks) and is held.

Abbreviations: Centers for Medicare & Medicaid Services (CMS).

## What it means

The new file's dates or references do not fit, or an amount it prints does not follow from the inputs beside it. Nothing from it is in use. The checks find anomalies; they cannot say whether CMS meant the change.

How much a release changes never holds it; a critical finding sends a notice instead ([below](#critical-findings)).

## Check

On **Releases** in administration, open the held release: each failed check with what it compared, and the passed ones. Compare with CMS's own announcement for the release, if there is one.

## Fix

- The change is real, for example a new fee schedule year: **Approve**. The approval covers this file and the failures shown; any other failure holds it again.
- The file is wrong: **Reject**. A corrected file from CMS arrives as a new release at a later check.
- The ZIP code file it refers to is not loaded yet: **Retry** once it is.

The alert resolves when the release is no longer held for validation.

## Critical findings

A notice says a release is in use, and far more of it changed than usual (a critical finding): it removed more than half of a table's rows, or moved amounts by more than the extreme ratio. Nothing is on hold. On **Releases**, choose **In use, changed more than usual**, open the release and compare its biggest changes, and the items it no longer has, with CMS's file, one link away.

- The change is what CMS published: **Dismiss this note**, or leave it.
- The file was read wrong or CMS withdrew it: **Roll back**. The release before it is in use again at once.

A corrected file from CMS resolves the notice when its revision is published. When automatic publication is off, the release waits for approval and its hold states the critical findings; approving it keeps them, and no notice follows.

If a dataset's changes are routinely larger than its publication bounds, change the bounds on **Settings**.

## Related

- [Release held](release-held.md)
- [Decision 0060: Change checks report instead of holding](../adr/0060-change-checks-report.md)
- [Runbooks](README.md)
