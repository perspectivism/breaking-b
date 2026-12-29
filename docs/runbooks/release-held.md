# Release held

**Alert** `ReleaseHeld`, warning: a release of a dataset has been held for over an hour, for any reason.

Abbreviations: Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT).

## What it means

The release is waiting for a person, or for something to change. Nothing from it is in use. The reason decides what to do.

## Check

**Releases** in administration shows each held release, its reason and stage, and its detail. The **Data integrity** dashboard lists held releases by reason and stage.

## Fix

| Reason | Do |
| --- | --- |
| `approval` | Review and **Approve**, or **Reject** |
| `error` | If the detail says the file could not be saved, make room on the volume for downloaded files. **Retry**; if it fails again, see [Ingestion failing](ingestion-failing.md) |
| `file` | **Retry**, or supply the file on **Releases** |
| `layout` | Apply a mapping pack, edit the definition on **Sources**, or ask Foundry for a proposal ([when CMS changes something](../data-pipeline.md#when-cms-changes-something)) |
| `license` | An Admin reads and accepts the license text on **CPT content** |
| `link`, `terms` | Edit the definition, or verify the terms again on **Sources** |
| `validation` | See [Validation failure](validation-failure.md) |

## Related

- [Data pipeline: release lifecycle](../data-pipeline.md#release-lifecycle)
- [Runbooks](README.md)
