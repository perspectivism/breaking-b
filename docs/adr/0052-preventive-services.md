# 0052: Preventive services without cost sharing

- **Status:** Accepted
- **Date:** 2026-12-18
- **Affected scope:** ADJ-06, MOD-03, CPT-01, CPT-06, DOC-01, EXP-08; F1

## Context and problem statement

Medicare pays the full amount for many preventive services, without the deductible, copayment or coinsurance (42 CFR 410.152(l) and 410.160(b)). Fee schedule files do not say which codes these are, so the physician fee schedule and anesthesia charged them the deductible and 20 percent like any other service. Many are Current Procedural Terminology (CPT) codes, which the repository cannot hold.

## Considered options

1. **Use the outpatient code editor's flags.** CMS's editor marks codes free of cost sharing, but for hospital outpatient claims only: it leaves out services practitioners bill, annual wellness visits among them.
2. **Read every code from CMS's pages.** Without a CPT license, even Level II services would be wrong.
3. **Build in the Level II codes, and read the CPT codes from CMS's pages for an Admin to confirm.**

## Decision outcome

Chosen: option 3, with CMS's Medicare Preventive Services guide (MLN006559) as the list.

- **Level II codes** are in `data/rules/preventive.json`, by service. A code the guide says has cost sharing, or has none only under a condition the claim line does not show, is left out.
- **CPT codes** come from the seven of the guide's pages that list a code practitioners are paid for, each a role of [decision 0021](0021-payment-modifiers.md): read only while CPT content is enabled, confirmed with the payment modifiers, and never in the source code. A page counts only if it says the patient pays "No copayment, coinsurance, or deductible".
- **Until every list is confirmed,** what Medicare and the patient pay for a CPT code in no confirmed list is unknown, with the reason, and the allowed amount is still shown. A code could be on the list that is missing, and unknown is better than wrong.
- **A colorectal screening that became diagnostic** (modifier PT) has no deductible. The procedure's coinsurance is 15 percent through 2026, 10 percent from 2027 through 2029 and none from 2030 (42 CFR 410.152(l)(5)(i)). For anesthesia and sedation, chapter 18 of the Claims Processing Manual (60.1.1) says only that the deductible is waived, so their coinsurance is unknown.
- **Dates:** the guide describes the present, so the list applies from 2026-01-01. Before that, the split of a listed service is unavailable.
- **Hospital outpatient:** Addendum B gives these services a copayment of zero. One that CMS also lists as preventive has no deductible; for any other, whether the deductible applies stays unknown.
- **Coverage conditions,** such as how often Medicare pays for the service, are not checked, and the estimate's label says so.

### Consequences

- Good: each free service traces to a CMS page, and the code editor's flags serve as an independent check in the local tier.
- Bad: an operator with CPT content must confirm seven more lists before any CPT code's split is shown.
- Bad: the Level II list is kept by hand, and each year's rule needs a review.
- Bad: three contractor-priced CPT codes that the editor marks as free are on no page of the guide, and get the usual cost sharing ([open items](../open-items.md)).

## Implementation

- **Web pages as documents:** an entry of `data/documents/documents.yaml` with a `part`, a CSS selector, is a web page. Only that part's text is kept, one line for each block, without scripts, styles, forms and buttons; a page without the part leaves a notice and the last version in use. A page may have at most 2 mebibytes.
- **Engine:** `PreventiveServices` decides the split for the physician fee schedule and anesthesia, and reports the check `common.preventive-services`.
- **Tests:** engine and reader tests with synthetic CPT-shaped codes built at run time. The local tier reads the maintainer's copies of the seven pages, compares both lists with the editor's flags for every code the physician fee schedule pays, and prices a wellness visit at CMS's published amount.

## Related

- [Decision 0021: payment modifiers](0021-payment-modifiers.md)
- [Physician fee schedule](../payment-systems/physician-fee-schedule.md#preventive-services)
- [Pricing explanations](../pricing-explanations.md#what-the-patient-and-medicare-pay)
