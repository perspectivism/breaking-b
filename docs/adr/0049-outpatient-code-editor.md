# 0049: The outpatient multiple procedure discount from CMS's code editor files

- **Status:** Accepted
- **Date:** 2026-12-17; packaging and cost sharing lists added 2027-01-02
- **Affected scope:** PS-OPPS, ENG-09, ING-20, ING-21, CPT-04, CPT-09; F1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

Chapter 4 of the Medicare Claims Processing Manual (10.5) discounts multiple procedures furnished in one operative session, which a claim does not show. Breaking B took the T procedures on one date for one hospital to be a session under the Outpatient Prospective Payment System (OPPS), and left any line with a Level I modifier unpriced, including the bilateral, reduced services and discontinued procedure modifiers that change the discount ([open item 93](../open-items.md)).

The Centers for Medicare & Medicaid Services (CMS) Integrated Outpatient Code Editor (I/OCE) assigns each line its discount formula, and edits that return or reject a claim. Its quarterly data files and specification are served only through CMS's license page for the American Medical Association's (AMA) Current Procedural Terminology (CPT) and the National Uniform Billing Committee (NUBC) Official UB-04 Specifications, which the American Hospital Association (AHA) copyrights. That page shows a text other than the AMA license the Licenses page already shows. The files must be available after a fresh deploy once an Admin agrees to the terms.

## Considered options

1. **Load the I/OCE data files as a dataset with a license of its own on the Licenses page, and apply the specification's formulas.**
2. **Keep the date grouping and leave modifier lines unpriced.** The specification confirms the grouping, but bilateral, discontinued and repeat procedures would stay unpriced.
3. **Write the I/OCE's code flags into Breaking B.** That would commit the AMA's and AHA's licensed content.

## Decision outcome

Chosen: option 1, because it prices the lines with CMS's own assignment and commits no licensed content.

- **Grouping.** The I/OCE specification (version 27.3, 3.1.1 and 5.3) splits a claim by date of service and ranks its T procedures by Ambulatory Payment Classification (APC) payment. Breaking B does the same within each hospital's claim. When one procedure of a day has no estimate, or lacks what its formula needs, the day's other procedures wait for it, since the ranking depends on it.
- **Formulas.** Breaking B applies formulas 1 to 5, 8 and 9 of the tables in 5.3.1 and 5.3.2, by the line's role, its code's bilateral kind and its status indicator. The shares are 50 percent: the multiple procedure discount from chapter 4 (10.5), and the discontinued procedure share from chapter 4 (20.6.4). Each share is truncated to eight decimal places, as CMS's OPPS Pricer does.
- **Conditionally packaged services paid on their own (5.4.1).** A service with status indicator Q1 or Q2 that is not packaged is ranked under its APC's status indicator, is paid for one unit (payment adjustment flag 11), and ignores the bilateral modifier. A composite candidate (Q3) paid on its own takes its APC's status indicator for the ranking, and packages a Q1 or Q2 service as that indicator would. When the APC of a Q1 or Q2 service paid on its own is comprehensive (J1), it packages the claim. Of services with equal rates, a Q1 service is paid before a Q2 one, then the first entered: the specification is silent, and the I/OCE program does this.
- **Composites and comprehensive services (5.5, 5.5.5, 5.6.3).** A procedure discontinued before anesthesia or reduced is no composite candidate. The bilateral modifier on a conditionally or independently bilateral imaging code counts as two units toward an imaging composite. A discontinued J1 service leaves the claim without a complexity adjustment, the primary service discontinued before anesthesia or reduced takes the terminated share of its APC, and the bilateral modifier on the primary service pairs it with itself as a second unit does.
- **Edits.** As the I/OCE returns or rejects such lines, Breaking B gives no estimate for a discontinued procedure billed for more than one unit, or with the bilateral modifier on a conditional or independent bilateral code (edit 37); for that modifier on such a code with more than one unit (edit 74); or for an inherently bilateral code billed more than once on a date without a repeat procedure modifier (edit 17). For a visit, condition code G0 lifts edit 17; Breaking B does not take condition codes, so such visits are not priced. Without the I/OCE files, edit 17 is not made, and the coding edits check says so. Packaging and the discount leave rejected lines out (5.4.1, 5.5). CMS returns the whole claim under edits 37 and 74, but Breaking B leaves only the returned line without an estimate and estimates the others with it on the claim, which tells the hospital what the corrected claim would pay. A line whose amount depends on how it is corrected waits. The corrected line has one unit, so its units as billed are not held against its medically unlikely edit, which would take it off the claim (added 2027-01-02).
- **Modifiers.** The bilateral and reduced services roles are confirmed as for the physician fee schedule ([decision 0021](0021-payment-modifiers.md)). Four roles are added from chapter 4: discontinued before anesthesia and after anesthesia (20.6.4), and repeat procedure by the same or another practitioner (20.6.5). The physician fee schedule does not read these four. The code holds the words that define them, never a modifier. A repeat procedure is not discounted (5.3.1), and is recognized by its role without the I/OCE files. Another modifier the I/OCE marks as not discounted keeps its line out of the ranking without a role, but only with the files; without them, the line's reason names the missing files. Any other Level I modifier still leaves its line unpriced, even with a supplied rate.
- **Data.** The `ioce` dataset reads three tables of each release: the versions and their dates, each code's bilateral kind and device-intensive flag, and each modifier's not-discounted flag. It also reads which codes the imaging modifiers and an off-campus department's payment depend on (5.19, 5.24 and 5.25) and, since 2027-01-02, the lists that decide packaging and cost sharing: what a comprehensive APC leaves out, the services paid in full, those packaged into critical care, separate procedures among the inpatient-only ones, the procedures' comprehensive ranks, the primary procedure of each software add-on code, and the device's part of a procedure's rate. Until then these cases were withheld. `readAgainBelow` has releases loaded before that read again. Every row gives the first and last version it applies to. Pricing finds the version for the date of service, and keeps only the codes and modifiers that change a payment. A line that needs the data has no estimate until a release covers its date; lines without such modifiers do not need it. CMS's page labels quarters before 2023 in bold rather than with headings, so discovery dates a link by the nearest heading, or bold words the heading pattern matches, above it.
- **Device not used.** A device-intensive procedure discontinued before anesthesia loses the device's part of its rate before the discount. CMS's Pricer shares the claim's device amounts over every line it pays, by rate, and takes only the procedure's own share off, so Breaking B does too.
- **The program where the specification is silent.** CMS's I/OCE and OPPS Pricer were run on made-up claims on 2027-01-01, and Breaking B follows what they pay. One exception: for a service paid in full, the specification lowers an X-ray with modifier FX or FY (payment adjustment flags 23 and 24), and the V27.3 program passes no such flag on. Breaking B follows the specification. No code of either program is in the repository.
- **Not priced.** Both sides of a repeat procedure with status indicator T, for which the specification gives no formula. A discontinued or reduced service paid through comprehensive observation APC 8011, for which it gives no rule.
- **A license of the dataset's own.** A definition with `terms.ownLicense` records the text its license page shows under the dataset's id, even when the same words are recorded as the AMA's. The `ioce` definition must keep `terms.ownLicense`, so an edit cannot turn its license into the AMA's. The Licenses page lists it as its own item, with its own statements and no other license required, and only its acceptance lets the files in. The AMA license alone does not. The Level I rows load only while CPT content is kept, as for any CMS file. Accepting asks ingestion to check at once, so the files load within about a minute. Withdrawing asks ingestion to delete the dataset's Level I rows and archived originals. A new text from CMS must be accepted again.
- **Filtered releases.** The archive keeps a filtered copy beside every licensed original, so a filtered copy does not show that a release lacks Level I rows. Publishing records whether they were loaded, a removal clears that record, and pricing reads it for every dataset, so a Level I code missing from a licensed release is reported as missing, not as filtered. Migration 0052 sets the record for files published before it from the Level I rows their releases hold.

### Consequences

- Good: bilateral, discontinued and repeat outpatient procedures are priced, with the I/OCE row cited in the trace, and lines CMS would return or reject are not.
- Good: a fresh deploy gets the files from CMS once an Admin accepts the license, with nothing licensed in the repository.
- Bad: the formulas follow the specification read on 2026-12-17. A later specification that changes them needs a code change.
- Bad: without the I/OCE license, lines with these modifiers stay unpriced, and the estimate says the source is held.

## Related

- [Hospital outpatient prospective payment system](../payment-systems/opps.md#multiple-procedures)
- [Data licensing](../data-licensing.md#license-pages)
- [Decision 0021: payment modifiers](0021-payment-modifiers.md)
- [Decision 0047: license checklist](0047-license-checklist.md)
- [Open items](../open-items.md)
