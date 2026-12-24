# 0068: CMS's CPT descriptions, where the operator's own file has none

- **Status:** Accepted
- **Date:** 2026-12-24
- **Affected scope:** AI-02, AI-14, CODE-05, CPT-02, CPT-03, CPT-05, CPT-06, CPT-11, DB-03, DESC-01, DESC-02, DESC-03

## Context and problem statement

Spec 2 asks for Current Procedural Terminology (CPT) codes and descriptions from the Centers for Medicare & Medicaid Services (CMS) price files (CPT-02). Breaking B loaded the codes and prices only. Without an uploaded American Medical Association (AMA) file, a CPT code priced with no description, and search did not find it by its words. `docs/specification/requirements.md` had shortened the requirement to "Level I rows", and the tests followed it.

CMS's files describe CPT codes in the AMA's own words, mostly abbreviated. An uploaded AMA file has the long, medium and short descriptions of the same codes.

## Considered options

1. **Show both,** the uploaded ones first and CMS's under **Other descriptions**. The spec's first wording. CMS's abbreviation of a description the page already shows adds nothing.
2. **The uploaded file's descriptions for the codes it has, CMS's for every other code.**
3. **CMS's only when nothing is uploaded.** A code newer than the uploaded edition would have no description.

## Decision outcome

Option 2, chosen by the maintainer.

- **Sources.** The physician fee schedule's relative value file gives every CPT code it lists a short description. The clinical laboratory fee schedule gives a short and an extended long one, and lists codes the first file lacks. In the October 2026 files, every CPT code either one prices has a description. A few codes in other files are in neither: 50 vaccine administration codes, and at most 12 in any hospital, surgical center or coding edit file checked. They still price, without a description.
- **The extended long description, not the long one.** CMS cuts the long one at 80 characters, so 102 codes share theirs with another code; 9 share the extended one.
- **License.** The descriptions load only while the CPT license is accepted, are never in the filtered copy of a file, are shown only where CPT content is, and go with all CPT content, as do AI explanations written from them.
- **Files already loaded** are read once more at the next check, because their rows were published without descriptions. Prices stay in use meanwhile.
- **Search** covers both sources. When only CMS's words match a code the uploaded file has, the result shows the uploaded description and, under it, the words that matched (DESC-03).
- **Explain in plain language** explains the description shown, uploaded or CMS's, only while AI use of CPT content covers Foundry.
- **The date of service chooses the edition.** An operator may upload a file for each year. A date uses its year's edition, else the newest before it, else the oldest; codes in other editions only are not found for it. Each code appears once, worded as it was then.
- **Search by meaning** covers CPT descriptions while AI use of CPT content covers Foundry, and dental ones under the American Dental Association (ADA) license, as CODE-05 and CPT-11 ask. They were left out before, because vectors made from licensed text must be found and deleted when a permission ends. They now have their own table, keyed by code and text hash: search ignores them as soon as the permission ends, and the next embedding run, or the removal of CPT content, deletes them.
- **A vector index** for them. With 45,000 synthetic vectors, about one uploaded edition with CMS's files, one run in the development container took 107 ms to compare them all and 2.5 ms through a hierarchical navigable small world (HNSW) index, which finds nearly all of the closest rather than all.
- **Channels.** A caller who is not served CPT content gets 20 results without any. Before, CPT results were removed after the 20 were chosen.

### Consequences

- Good: CPT codes can be found by words, and each line says what its code is, with the CPT license alone.
- Good: a licensed test fails if a code the physician or laboratory file prices has no description.
- Bad: each release stores about 13,000 more rows, and an upload's table keeps its search words, which migration `0069_level_one_descriptions.sql` adds while searches wait.

## Related

- [ADR 0026: Administration: setup gate, CPT permissions and uploads](0026-administration.md)
- [ADR 0047: One license checklist for CPT, dental and contractor content](0047-license-checklist.md)
- [ADR 0067: Consistent access to CPT content following license acceptance](0067-consistent-cpt-access.md)
- [Data licensing](../data-licensing.md)
- [Search](../search.md)
