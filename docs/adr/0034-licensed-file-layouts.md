# 0034: Reading licensed CMS files to learn their layouts

- **Status:** Accepted
- **Date:** 2026-12-11
- **Affected scope:** CPT-09, ING-04, ING-11, TST-04, PS-PFS, PS-ANE, PS-CLFS, ADJ-10; C1, C2, C3, C4

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

Abbreviations: American Dental Association (ADA), American Medical Association (AMA), Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT), relative value unit (RVU).

## Context and problem statement

The physician fee schedule's relative value files, the anesthesia base units and, later, the laboratory, outpatient and surgical center files hold CPT content. Their record layouts, header rows and indicator values are published only inside the same archives, behind CMS's license page. A source definition written without them would guess at column positions, names and values, which the project forbids. The project's rules also kept coding agents from opening `data/licensed/`, where the maintainer keeps the licensed files.

## Considered options

1. Write the definitions from public descriptions only, and correct them when a release is held.
2. Have the maintainer copy each layout out by hand.
3. Let coding agents read the licensed files, narrowly, to learn layouts and pricing rules.

## Decision outcome

Option 3, chosen by the maintainer on 2026-12-11, who holds the licenses ("it's ok to read the file and extract what you need to know how to price … you have my permission and my authority").

- **What is read:** member names, header and layout text, the values an indicator takes and how often, the rows of Level II codes, and counts. Level I codes, CPT modifiers and descriptions are masked before anything is shown.
- **What never leaves:** no CPT code, modifier or description goes into the repository, a test, a fixture, a document, a log or a commit, nor to an AI model or web search ([CPT rules](../data-licensing.md#cpt-content)). The license does not permit those.
- **Licensed tier (TST-04):** tests that read the files run only where they are present, are skipped in public continuous integration, and report counts only.
- **What the files showed**, now in the source definitions: the fixed-width layouts of 2026 and 2027, the separate and the combined QP files, stand-ins for unassigned codes, the indicator values, and the GPCI and base-unit headers ([physician fee schedule](../payment-systems/physician-fee-schedule.md#release-files), [anesthesia](../payment-systems/anesthesia.md#release-files)); in C2, the laboratory files' member names, title rows, columns, and indicator and modifier values ([clinical laboratory](../payment-systems/clinical-lab.md#release-files)).

### Consequences

- Good: definitions follow the published layouts, and the licensed tier checks them against the real files.
- Good: indicators are typed by the values the layout defines, so a shifted column is refused.
- Bad: an agent sees licensed content, so a masking mistake could leak a code into its output. Output is masked by shape, and nothing written from it is committed without the CPT guard.
- Bad: the relative value file's header also states the ADA's copyright on dental codes, which start with D. Breaking B stores those codes, with no description, as it stores other Level II codes; whether that needs a license of its own is an [open item](../open-items.md) for the maintainer. Decided in [decision 0047](0047-license-checklist.md): dental content loads only under an Admin's ADA confirmation.

## Related

- [ADR 0021: CPT payment modifiers](0021-payment-modifiers.md)
- [Data licensing](../data-licensing.md)
- [Data pipeline](../data-pipeline.md#licensed-content)
