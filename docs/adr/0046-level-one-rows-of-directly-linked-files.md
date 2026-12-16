# 0046: The CPT rows of directly linked CMS files load under the license CMS shows for them

- **Status:** Accepted
- **Date:** 2026-12-16
- **Affected scope:** CPT-02, CPT-04, CPT-06, CPT-09, ING-20; F1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

**Download from CMS files** ([CPT-02]) names the physician fee schedule relative value (RVU) files as a source of Current Procedural Terminology (CPT) codes. Breaking B kept the Level I rows of a file only when its link went through CMS's American Medical Association (AMA) license page. CMS links the RVU files directly, so a live run on 2026-12-16 under an accepted license loaded every RVU release without its CPT rows, and no CPT code had a physician rate. CMS still shows its license for those files: `https://www.cms.gov/license/ama?file=<the file's path>` answers for the RVU27A file (read 2026-12-16).

Two more gaps showed in the same run. Accepting the license changed nothing until each dataset's next scheduled check, up to the check interval later. A release loaded before the acceptance stayed without its CPT rows, since unlicensed files are archived only as their filtered copy, until CMS published the next one. [CPT-04] says that after acceptance the application syncs the files the terms cover, and that how a file is linked never decides.

## Considered options

1. **The definition names the license page that covers the file; the file loads without a license, and with its CPT rows once that page's text is accepted.** A release loaded without them is retrieved again as a new revision.
2. **Require the license for the RVU files (`licenseRequired`).** CPT rows would load, but an instance without a license would get no physician rates at all.
3. **Keep the rows of every file once any license text is accepted.** Simpler, but nothing would tie the file to the text accepted.

## Decision outcome

Chosen: option 1, because it keeps Level II pricing free of any license and ties each file's CPT rows to the text CMS shows for that file.

- **Coverage.** A definition that lists a license page without `licenseRequired` downloads its directly linked files as before, without their Level I rows. When Level I content is kept (Download from CMS files, or Upload your own) and an Admin has accepted the text the page shows for the file's path, the rows are kept and the original is archived beside the filtered copy. A page that cannot be read leaves the rows out; a later check retries. The physician fee schedule definition (version 3) lists the page; so did six others already, whose directly linked releases now follow the same rule.
- **Revision.** At each check, a release whose archive holds only the filtered copy, and whose file a license now covers, is downloaded again and loaded as a new revision, recorded with the cause "a license now covers its Level I rows". Its row-change check compares only the Level II rows when the release it replaces had no Level I rows.
- **Due at once.** Each check records the CPT license state it ran under: the newest acceptance, the newest withdrawal and the last change of the CPT content mode. A dataset whose recorded state differs is checked at the worker's next run, without waiting for its interval. Both values come from the database, so no two clocks are compared.
- **Removal.** Removing CPT content ([CPT-06]) deletes every archived original that has a filtered copy beside it, whatever its link.

### Consequences

- Good: an instance that accepts the license gets CPT rates from the RVU files, including releases it loaded before.
- Good: held licensed files load at the next worker run after acceptance.
- Bad: each covered release is downloaded again once after acceptance.
- Bad: every dataset is checked once more after any acceptance, withdrawal or mode change.

## Related

- [Data licensing](../data-licensing.md#license-pages)
- [Data pipeline](../data-pipeline.md)
- [Open items](../open-items.md)

[CPT-02]: ../../specs/02-application/spec.md#62-cpt-content-modes-licensed
[CPT-04]: ../../specs/02-application/spec.md#62-cpt-content-modes-licensed
[CPT-06]: ../../specs/02-application/spec.md#62-cpt-content-modes-licensed
[CPT-09]: ../../specs/02-application/spec.md#62-cpt-content-modes-licensed
[ING-20]: ../../specs/02-application/spec.md#7-cms-data-ingestion
