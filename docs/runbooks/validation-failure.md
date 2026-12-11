# Validation failure

**Alert** `ValidationFailure`, warning: a release failed one of its [checks](../data-pipeline.md#checks) and is held.

Abbreviations: Centers for Medicare & Medicaid Services (CMS).

## What it means

The new file differs from the release before it by more than the limits allow, or its dates or references do not fit. Nothing from it is in use. The checks find anomalies; they cannot say whether CMS meant the change.

## Check

On **Releases** in administration, open the held release: each failed check with what it compared, and the passed ones. Compare with CMS's own announcement for the release, if there is one.

## Fix

- The change is real, for example a new fee schedule year: **Approve**. The approval covers this file and the failures shown; any other failure holds it again.
- The file is wrong: **Reject**. A corrected file from CMS arrives as a new release at a later check.
- A limit is too tight for this dataset: change its publication bounds on **Settings**, then **Retry**.

The alert resolves when the release is no longer held for validation.

## Related

- [Release held](release-held.md)
- [Runbooks](README.md)
