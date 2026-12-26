# 0021: CPT payment modifiers from CMS's manual, confirmed by an Admin

- **Status:** Accepted
- **Date:** 2026-12-09
- **Affected scope:** MOD-01, MOD-03, CPT-01, CPT-06, CPT-07, CPT-10, ING-07, ING-20, ADM-10, EXP-09; B8, C1, C3, E1, E2

## Context and problem statement

Some Current Procedural Terminology (CPT) modifiers change what Medicare pays. The engine must know which modifier triggers which payment rule, and the repository holds no CPT content, modifiers included.

## Considered options

1. Put the modifiers in the source code: nothing to download or confirm. Whether modifiers alone are protected is disputed, the license that covers CPT on CMS's site restricts redistribution, and a public repository cannot take them back.
2. Have each operator write a mapping file
3. Read them from the Centers for Medicare & Medicaid Services (CMS) manual, for an Admin to confirm

## Decision outcome

Option 3, chosen by the maintainer on 2026-12-09.

- **Source code** names each payment rule and holds its percentages, dates and CMS source, but no CPT modifier.
- **Source:** the Medicare Claims Processing Manual, public on CMS's site: [chapter 23](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c23.pdf) labels fee schedule fields with their modifiers, and [chapter 12](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c12.pdf) has others. Breaking B reads them only once CPT content is enabled, and keeps the result in the operator's database. Removing CPT content removes it, and while the permission is withdrawn (CPT-10) its rules are unpriced.
- **Confirmation:** one administration screen lists every rule with the modifier found, the manual's words and a link to the page. The Admin can change or fill in any modifier and confirms all at once. It rejects what is not a valid modifier and warns when two rules share one. Until confirmed, or left blank, a rule's lines are unpriced.
- **Changed by an Admin:** kept beside CMS's value, with who and when, and labeled on results. A later manual never overwrites it; if CMS's value changes, the Admin chooses. Percentages cannot be changed.
- **Each new version of the manual** is compared with the confirmed list. Where it names a rule's modifiers otherwise, or no longer names them, the confirmed list keeps pricing, the rule is marked as changed by CMS, and the Admins get a notice, naming no modifier, until they confirm again. The screen then says what was added and removed, which version was confirmed and which is in use, with a link to the page.
- **A CPT modifier without a confirmed rule** is never ignored: its line is unpriced, with the reason. Modifiers that CMS says change no amount are such rules too.

### Consequences

- Good: no exception to the CPT rules or their guard.
- Good: every modifier traces to CMS or to a named Admin.
- Bad: reading a document can fail when CMS rewords it. It then holds the update.
- Bad: the first reading has no earlier one to compare with. The Admin's confirmation, and the fee files where they have the same modifier, stand in for it.
- Bad: a payment rule CMS adds is read only once the code names it and its words.
- Bad: the manual can lag behind a final rule, so each year's rule still needs a review. Two rules need another source: terminated procedures in surgical centers (chapter 14) and the 2027 same-day reduction (the final rule).

## Implementation

- **Sections read:** chapter 23, section 50.6, the Physician Fee Schedule Payment Policy Indicator File record layout, whose field names carry the modifiers of the preoperative, intraoperative and postoperative percentages, multiple procedures, bilateral surgery, assistant at surgery, co-surgeons and team surgeons. Chapter 12: section 20.5 for the modifiers that change no amount, 40.2 for unusual and reduced services and a return to the operating room, and 40.4 for those paid apart from the global surgical package. Transmittal R14071OTN (change request 14517, 2026-12-07): its summary names the office and outpatient visits of the 2027 same-day reduction, as ranges of Level I codes, and their modifier; the two are read as roles like the others, the ranges expanded to every code, and confirmed with them. The code holds the words around each modifier or range, never a modifier or code.
- **Chapter 4 (added 2026-12-17):** section 20.6.4 defines the modifiers for an outpatient procedure discontinued before or after anesthesia, and section 20.6.5 those for a procedure repeated by the same or another practitioner, each heading its own definition. Section 20.6.6 repeats the repeat procedure definitions, so each role reads only its own section. The outpatient prospective payment system uses these four roles with the bilateral and reduced services roles ([decision 0049](0049-outpatient-code-editor.md)); the physician fee schedule does not read them, so a modifier confirmed only for one of them still leaves a physician line unpriced.
- **Two lists of codes (added 2026-12-19):** chapter 12, section 50, names the anesthesia code paid without time units, and Transmittal R11772OTN (change request 12656, 2022-12-29) the anesthesia and sedation codes that a colorectal screening's lower coinsurance extends to ([decision 0057](0057-screening-became-diagnostic.md)).
- **Code pair edits (added 2026-12-26):** booklet [MLN1783722](https://www.cms.gov/files/document/mln1783722-proper-use-modifiers-59-xe-xp-xs-xu.pdf) defines the modifier for a distinct service and lists the eight other CPT modifiers that can bypass a procedure-to-procedure edit, each read as a role. The first also ends the imaging reduction for its line (change request 7747) and otherwise changes no amount, so every payment system takes it. The second says only what a modifier does to an edit: only the laboratory and hospital outpatient systems, where no such modifier changes a rate, price a line on it alone. Many of its modifiers are in another role too, which is no conflict to warn of. Chapter 23, section 20.9.1, has the same list, but Breaking B already reads other roles from that chapter, and the booklet also has the definition.
- **Visit complexity (added 2026-12-26):** [Transmittal R13753CP](https://www.cms.gov/files/document/r13753cp.pdf) (change request 14447, 2026-05-07) names the visits that could have G2211, which modifiers B1 and B2 replaced in 2027 "under the same circumstances", and lists the preventive services and vaccines that keep the increase on a separate visit; each is a list of codes read as a role. Its Level II codes are built in.
- **When:** the document check reads them while it holds the file, only while CPT content is enabled. A version put in use before then is fetched again once to read them. A rule whose words are not found is kept as not found.
- **Storage:** `release.payment_modifier_reading` per version, with the words (at most 2,000 characters), section and page; `ops.payment_modifier` for the confirmation, with the manual's modifiers when confirmed. Pricing reads only `release.payment_modifier`, a view that is empty while no license is chosen: withdrawing the license empties it, while one that ended or whose text changed leaves the lists pricing. No role that reads for people sees any of them.
- **No list is confirmed unseen (added 2026-12-23).** A page opened before the documents were read had empty boxes, and confirming it saved every list blank; once read, each was then called changed by CMS. A confirmation now names CMS's lists as the Admin saw them and is refused when one was read since, or when another Admin saved the lists after the page was opened: `GET` gives a `version` that the `PUT` sends back. A role left blank that no document names yet stays unconfirmed, and one first read after a confirmation waits to be confirmed. The screen marks a list saved blank although CMS names something for it, asks before saving one, and has one button that takes CMS's list for all that wait.
- **From first-run setup (added 2026-12-23).** The Admin may choose there to use CMS's lists, and the one setup button does. Ingestion then confirms each list in that Admin's name when it first reads it, and the audit log says so. It never touches a list already confirmed, so one CMS changes later is shown with what changed and waits. A list saved on the screen reaches pricing within a minute, once every copy of the app has read it; before, it waited for the next data load.
- **Screen and API:** `GET` and `PUT /api/v1/admin/cpt/payment-modifiers`. While the CPT license is not in force (none accepted, withdrawn, ended, or its text changed) no modifier or words are shown and a confirmation is refused. The lists saved before keep pricing after the license ended or its text changed, and stop when it is withdrawn. The audit log names the rules that changed, never the modifiers.
- **Engine:** the physician fee schedule applies each confirmed role as [its document](../payment-systems/physician-fee-schedule.md#global-surgery-and-split-care) describes: shares of the global package from the relative value file's percentages, which ingestion now reads; 62.5 percent for each of two surgeons; 16 percent for an assisting physician; the bilateral modifier as both sides on one line; unusual services labeled; reduced services and teams priced by report. Anesthesia takes only the modifiers that change no amount. A Level I modifier no Admin confirmed still leaves the line unpriced.
- **Tests:** the reader tests use synthetic letter-first modifiers in made-up manual text, and the engine tests use synthetic digit-first modifiers in a shape no real modifier has, with codes built at run time; the local tier reads the maintainer's copies of chapters 4, 12 and 23 and the transmittals and checks that every rule is found with the expected count of modifiers or codes, printing none.

## Related

- [Data licensing](../data-licensing.md)
- [Physician fee schedule](../payment-systems/physician-fee-schedule.md)
- [Hospital outpatient prospective payment system](../payment-systems/opps.md#multiple-procedures)
