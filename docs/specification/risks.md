# Risks, assumptions and open questions

What could go wrong, what is taken as true without proof, and what is undecided. Each payment system document keeps its own open questions; maintainer decisions are in [open items](../open-items.md#decisions).

Abbreviations: Azure Kubernetes Service (AKS), Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT), protected health information (PHI).

## Contents

- [Risks](#risks)
- [Assumptions](#assumptions)
- [Limitations](#limitations)
- [Unresolved questions](#unresolved-questions)
- [Related](#related)

## Risks

| Risk | Effect | Response |
| --- | --- | --- |
| A payment rule is misread | Wrong prices | Official expected amounts, cited rules, evidence status shown |
| CMS changes a column's meaning but not its name | Wrong prices | Change bounds and samples; checks cannot prove meaning, so rollback stays quick |
| Rule interactions have no official example | Unproven amounts | Labeled unverified, or withheld |
| File terms stay unverified | Datasets stay held, R1 included | Record terms for R1 files first, in B2 |
| CPT license terms limit use | R2 and R3 unusable for some operators | Off by default; the operator decides with the license in view |
| Uploaded claims leak | Privacy harm | Nothing raw kept; no path to AI; log scans |
| Hidden instructions mislead a model | Misleading explanation | Read-only tools; amounts never come from a model |
| Datasets do not fit in memory | Slow or costly pods | Measured in B3 and C3; coding edits can stay in the database |
| Azure previews and retirements | Rework | Versions pinned; decisions recorded before B12 |
| Azure cost surprises | Operator's bill | Estimate first, budget alert, verified teardown |
| One maintainer | Slow fixes when CMS changes | Mapping packs reach every instance; Admins can fix their own |
| 835 fields stay unsupported | R4 cannot finish | Maintainer decision at A3 |

## Assumptions

| Assumed | Until |
| --- | --- |
| Deductible applies by date of service, then line order | Never: Medicare uses the order it processes claims, which cannot be known ([42 CFR 410.160(c)(2)](https://www.ecfr.gov/current/title-42/section-410.160)), so this stays a labeled convention. CFR is the Code of Federal Regulations |
| Worksheet lines share one patient and practitioner | Stated on the worksheet |
| CMS's public physician files use the database layout's indicator values | Files are parsed in C1 |
| ZIP files reach back to January 1 each year (GEO-01) | Confirmed in B3 |
| Ambulance add-ons continue as the 2027 file shows | The law is read |
| One web search tool call is one billed search | P4 |
| Census ZIP areas are close enough to suggest nearby ZIP codes | B7; the user always confirms |

## Limitations

- Estimates only, for Original Medicare Part B; no secondary payers.
- Rules needing claims history are reported, not guessed.
- Prices go back only as far as files CMS still lists.
- Ambulance amounts come from files CMS calls informational.
- One contractor's schedule at first; other contractor-priced services stay unpriced.
- Uploaded files are read for pricing, not checked for conformance.
- Breaking B makes no claim of compliance with the Health Insurance Portability and Accountability Act.

From B1 these move to `docs/known-limitations.md`.

## Unresolved questions

| Question | Blocks | Settled in |
| --- | --- | --- |
| Terms of each R1 file (ING-20) | Automatic download | B2 |
| Which sources may define 835 amounts | R4 | A3, maintainer |
| Database reads while pricing: rate limits, CPT permission and older snapshots (ENG-08) | Nothing yet | A3, ADR (architecture decision record) |
| Order of physician adjustments, and the 2027 same-day reduction | R2 amounts | C1, C3 |
| Scopes of imaging, therapy and other reductions | R2 amounts | C3 |
| Equipment modifier combinations and unexplained zeros | Some R1 equipment codes | B4 |
| Lesser-of rules for ambulance base rates and drugs; zero charges | Labels on those lines | B4, B5 |
| Other Part B payment systems (PS-01) | Nothing | A3 |
| Certificates for an Azure DNS label | Public HTTPS | Before B12 |
| Web search display terms | Web lookup | Before B10 |
| Local Foundry sign-in | Local AI | Before B10 |
| Outpatient Provider Specific File | R3 hospital pricing | E2 |
| Which values carry CMS reference amounts (PS-10) | That feature | C1 |

The full list, with sources: [Phase A questions](phase-a-questions.md).

## Related

- [Open items](../open-items.md)
- [Phase A questions](phase-a-questions.md)
- [Scope and exclusions](scope.md)
