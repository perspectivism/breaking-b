# Data licensing

What Breaking B may download, keep and show. This is a description of the software, not legal advice.

## Contents

- [Two kinds of code](#two-kinds-of-code)
- [Without a license](#without-a-license)
- [Terms of each source](#terms-of-each-source)
- [License pages](#license-pages)
- [Licenses page](#licenses-page)
- [CPT content](#cpt-content)
- [Dental content](#dental-content)
- [Where CPT content never goes](#where-cpt-content-never-goes)
- [X12 transactions](#x12-transactions)
- [UB-04 values](#ub-04-values)
- [For contributors](#for-contributors)
- [Related](#related)

## Two kinds of code

The Centers for Medicare & Medicaid Services (CMS) prices services by Healthcare Common Procedure Coding System (HCPCS) codes:

- **Level II** codes are published by CMS.
- **Level I** codes are Current Procedural Terminology (CPT), which the American Medical Association (AMA) licenses.

Dental codes, which start with D, are the American Dental Association's (ADA) Code on Dental Procedures and Nomenclature (CDT). CMS's files carry them with the ADA's copyright, and Breaking B keeps them only under [dental content](#dental-content).

A new installation uses Level II only, until an Admin chooses [CPT content](#cpt-content) and accepts its license.

**Public-use data.** CMS publishes its fee schedules, code files and manuals on a site it calls "a public domain web site" ([Terms of each source](#terms-of-each-source)). Breaking B downloads, keeps and shows that data without a license. Level II codes and their descriptions are part of it: CMS's [Alpha-Numeric HCPCS](https://www.cms.gov/medicare/coding-billing/healthcare-common-procedure-system/alpha-numeric) page offers the files with no license or license notice (read 2026-12-09), so Breaking B shows none for them. The public domain statement does not cover CPT content on the same site.

## Without a license

| A file that | Is |
| --- | --- |
| Holds no CPT content | Downloaded, archived and used whole |
| Holds some, or might, and its terms permit retrieval | Read without its CPT rows. Only the filtered copy is archived, with the checksums of both |
| Needs a license accepted, by its license page or its definition | Listed, not downloaded |

Without a license, a row is kept only if its code has the shape of Level II. A code of neither shape holds the release, and nothing of it is archived. The archived copy keeps only the fields that are loaded, because notes can quote CPT content. Four datasets are filtered whenever no license is accepted:

- [Part B drugs](reference/dataset-inventory.md#part-b-drugs) holds codes of both levels.
- [HCPCS codes](reference/dataset-inventory.md#hcpcs) holds Level II codes, but its layout says descriptions can be the AMA's. A description with a word that looks like a CPT code is left out.
- [Medicare service groups](reference/dataset-inventory.md#service-groups) lists codes of both levels, without descriptions.
- [Laboratory travel allowance rate](reference/dataset-inventory.md#lab-travel-rate) is read from a document that can quote CPT codes. With or without a license, only the sentences that state the rate are kept.

CMS's manuals quote CPT codes too. Breaking B keeps [only the passages found free of them](data-pipeline.md#cms-documents).

While CPT content is enabled, Breaking B also reads the [payment modifiers](adr/0021-payment-modifiers.md) from the Medicare Claims Processing Manual: chapter 23, section 50.6, names fee schedule fields with their modifiers, and chapter 12, sections 20.5, 40.2 and 40.4, names others. It keeps each rule's modifiers, the manual's words and the page where people cannot read them. An Admin checks them on the CPT content page and confirms every rule at once; pricing uses only confirmed modifiers, and only while CPT content is enabled. The modifier search of the web app, REST API and MCP finds them, each only where CPT content is served, with the manual's words or Breaking B's own. When a new version of a chapter names them otherwise, the confirmed list keeps pricing and the Admins get a notice until they confirm again. The CPT codes of preventive services without cost sharing are read from seven of CMS's web pages and one transmittal, and confirmed the same way ([decision 0052](adr/0052-preventive-services.md)).

CMS's list of codes for the physician self-referral law is never used as a source of CPT codes or prices: it covers only some services.

## Terms of each source

Every source definition records what its terms allow: retrieve, store, use, and serve the file itself to users. It also records where the terms are, when they were read, and the words they rest on. The [inventory](reference/dataset-inventory.md) shows each.

How a file is linked never decides. A source without verified terms is not downloaded. Before each download Breaking B reads the terms page again; if the recorded words are gone, the release is held.

The CMS datasets rest on CMS's statement that its site "is a public domain web site" ([Link to us](https://www.cms.gov/about-cms/web-policies-important-links/about-website/link-to-us), read 2026-12-08). That does not extend to CPT content on it.

First Coast's contractor-priced fees ([contractor fees](payment-systems/contractor-fees.md)) rest on its [terms of use](https://medicare.fcso.com/help-and-references/terms-use), revised July 28, 2026 and read 2026-12-16: "You may download and make copies of the content and other downloadable items displayed on this site for personal, noncommercial use only", keeping the notices; other copying needs First Coast's written permission. The revision kept them as they were, on a redesigned page whose terms Breaking B reads from its article. Nothing of First Coast's is downloaded or used until an Admin accepts these terms on the [Licenses page](#licenses-page); withdrawing them stops pricing with its fees within a minute and deletes its rows and archived files ([decision 0050](adr/0050-contractor-terms-before-use.md)). Its files hold CPT rows, and no license page gates them: the accepted terms are also the license for those rows, which load only while the AMA license is accepted too ([decision 0047](adr/0047-license-checklist.md)). Otherwise they are dropped. Deciding whether a deployment's use is Medicare, noncommercial use under these terms is the operator's responsibility.

CMS's Medicare Provider and Supplier Taxonomy Crosswalk on `data.cms.gov`, which bulk jobs read for the [provider type](bulk-and-edi.md#837p-files), rests on the same statement. Its taxonomy codes are the National Uniform Claim Committee (NUCC) code set, which the AMA copyrights; NUCC's site says commercial products using it need a license (nucc.org, read 2026-12-13). Breaking B commits no taxonomy code: tests use made-up ones, each deployment downloads the crosswalk from CMS, and the file is never offered for download. It is downloaded and read only while an Admin confirms Breaking B's NUCC notice on the [checklist](#licenses-page). CMS's Hospital Enrollments, also on `data.cms.gov`, rests on the same statement and holds no code set.

CMS's Restructured BETOS Classification System on `data.cms.gov`, which [search](search.md#everyday-names) reads for the group of services each code is in, rests on the same statement, and the site's catalog marks it a government work (read 2026-12-25). It has no descriptions but lists CPT codes, with no license page, so its CPT rows are kept only while CPT content is and an Admin's acceptance of the AMA license holds, and the file is never offered for download ([decision 0073](adr/0073-medicare-service-groups.md)).

The Census Bureau's ZIP Code Tabulation Area (ZCTA) to county relationship file ([decision 0041](adr/0041-zip-code-areas.md)) rests on its [open government](https://www.census.gov/about/policies/open-gov.html) page, read 2026-12-12: "The U.S. Census Bureau publishes its data as open data, meaning it is freely available for use and re-use by the public." Works of the United States government have no copyright (17 U.S.C. 105).

The notice of the Part B deductible is a Federal Register document, read from the Government Publishing Office's site ([decision 0078](adr/0078-yearly-values-from-documents.md)). Its [policies](https://www.govinfo.gov/about/policies), read 2026-12-31, quote the law: "Copyright protection under this title is not available for any work of the United States Government" (17 U.S.C. 105).

## License pages

CMS puts some files behind a page that shows the AMA's license. Breaking B reads the text on that page, keeps it verbatim with its checksum and address, and downloads the file only if an Admin has accepted exactly that text. One acceptance covers every file that shows it; a changed text must be accepted again. The file's address must be on `www.cms.gov` under `/files/`. Agents and automation never accept.

A direct link does not establish permission (ING-20). CMS links the medically unlikely edit (MUE) and add-on code edit tables directly, though they hold CPT content, and whether its license covers them is an open question ([Phase A](specification/phase-a-questions.md), item 10). Their definitions say so (`licenseRequired`): such a file is downloaded only once an Admin has accepted the license text CMS shows for its path on the same license page, the one it shows for the procedure-to-procedure (PTP) edit files. Without it, the release waits as `held` with the reason `license`.

A license page can show a license other than the AMA's. CMS serves the Integrated Outpatient Code Editor (I/OCE) data files, which price outpatient multiple procedures under the [Outpatient Prospective Payment System (OPPS)](payment-systems/opps.md#multiple-procedures), only through its joint license for CPT and the National Uniform Billing Committee (NUBC) Official UB-04 Specifications, which the American Hospital Association (AHA) copyrights. Their definition must say `ownLicense`: the page's text is kept under the dataset's id, even where the same words are kept as the AMA's, and the [Licenses page](#licenses-page) lists it as its own license ([decision 0049](adr/0049-outpatient-code-editor.md)). Only its acceptance lets the files in; their Level I rows also need CPT content kept, as for any CMS file. Withdrawing it asks ingestion to delete those rows and the archived originals.

A license page can also cover a file that is used without one. CMS links the physician fee schedule relative value files directly, and shows its license for their path all the same; their definition lists that page without `licenseRequired` ([decision 0046](adr/0046-level-one-rows-of-directly-linked-files.md)). Such a file loads without its CPT rows, and with them once Level I content is kept and an Admin has accepted the text the page shows for it. A release loaded before that is downloaded again at the next check and loaded as a new revision. Accepting or withdrawing the license, or changing the CPT content mode, makes every dataset due at the worker's next run; an acceptance also asks the ingest job that carries out requests, every minute, to check those datasets then.

## Licenses page

The Licenses page lists every license this instance can accept, as the first step of first-run setup does ([decision 0047](adr/0047-license-checklist.md), [decision 0063](adr/0063-simple-first-use.md)):

| License | Covers | Accepted by confirming |
| --- | --- | --- |
| CPT codes and descriptions | Level I rows of CMS's files | The text CMS's license page shows, with its statements ([CPT content](#cpt-content)) |
| Dental codes and descriptions | Dental rows and descriptions in every file | Breaking B's notice: the Admin has read it and holds an ADA license covering this instance |
| Provider taxonomy codes | CMS's taxonomy crosswalk, which bulk jobs read for an 837P rendering provider's type | Breaking B's notice: NUCC's terms permit this instance's use, or a license from NUCC does |
| Outpatient code editor files | CMS's Integrated Outpatient Code Editor files, which price outpatient multiple procedures | The joint CPT and UB-04 license text CMS's license page shows for them ([license pages](#license-pages)) |
| A contractor's terms of use | That contractor's files, used only under them; their CPT rows also need the AMA license | The terms the contractor shows |

Each shows what it covers, its text and source folded under **Read the license**, and one **I accept** box, unticked, with the statements it confirms listed beside it. **Accept all** ticks every box. Ticking the CPT license preselects where CPT codes can be used, when nothing is saved yet, and AI use by Foundry models, for the Admin to review. **Accept selected and load data** accepts every ticked license with those places and the AI statements shown above it, all or nothing, then loads all of the current year; files already loaded are loaded again with what the licenses add within about a minute. While it works, the page's choices wait, and a bar under the button shows how many of the year's releases are done; the load goes on if you leave the page. Once the CPT license is accepted, changing only where CPT codes are used turns the button into **Save places**, which saves that and starts no load. Each license can be withdrawn on its own, and every acceptance and withdrawal is in the audit log. **Withdraw** asks first, there and on the CPT content page: it takes effect within a minute, and having the license back takes accepting it and loading its files again.

## CPT content

An Admin chooses one mode on the CPT content page, which has a row for each choice below, showing what is in force; open one to change it; accepting the CPT license in first-run setup or on the Licenses page chooses CPT codes from CMS files:

| Mode | What it does |
| --- | --- |
| No CPT codes | Level II only. Needs no license |
| CPT codes from CMS files | Keeps the CPT rows of the CMS files a license page covers |
| CPT codes from CMS files and your own AMA file | Keeps the CPT rows, as the mode above does, and adds descriptions from the operator's own AMA data file. Pricing still uses CMS files |

The last two need the license text CMS shows, whose terms are between the operator and the AMA, accepted by confirming every statement listed, none pre-checked: each with its own box on the CPT content page, all with the one **I accept** box on the license list; the acceptance records who, when, the text's checksum and an end date only if the license states one. An edition year is never an end date. The permission ends, on the server that made the change at once and on the others within 10 seconds, when the Admin withdraws it, when CMS changes the text beyond the years of its copyright notice ([ADR 0089](adr/0089-license-copyright-year.md)), or when a recorded end date passes, and CPT content stops being served until the text is accepted again.

- **Channels.** The web app, the Representational State Transfer (REST) application programming interface (API), bulk results and exports, archived file downloads and the Model Context Protocol (MCP) server each serve CPT content only under the accepted license. They start selected when an Admin accepts it, in setup, on the Licenses page or on the CPT content page, where they are then saved with **Save places**; untick what your license does not allow, there or later on the CPT content page ([decision 0067](adr/0067-consistent-cpt-access.md)). MCP also needs the MCP line of the artificial intelligence (AI) use attestation, since its clients are AI agents. Elsewhere a CPT code or modifier is refused and search leaves it out. Bulk results and payment reconciliation reports check the exports channel each time they are shown or downloaded, not only when the job was priced: while it is off, a line priced with a Level I code or modifier is shown as unavailable for that reason, and a report row compared with one as having no comparable estimate, without amounts or steps, and job totals leave it out. The codes and amounts from the user's own files stay.
- **AI use.** Foundry models, MCP clients and web search each need their own confirmed line. Setup includes all three by default, whether or not a Foundry resource is connected yet, and the Licenses page does the same when the CPT license is accepted there, each shown beside the button that confirms it. If the Foundry or web search line was left out, turning on AI or web lookup in **Settings → AI features** offers it, ticked. While the Foundry line is confirmed, CPT descriptions also take part in [search by meaning](search.md#by-meaning) and plain-language explanations. The CPT content page shows the web search line too, while web lookup is on. Without it, a lookup that may send CPT content is refused. A new acceptance ends the lines confirmed under the one before.
- **Archive.** With a license, the original file is archived beside the filtered copy, and pricing reads the original. Publishing records whether a file's Level I rows were loaded, and a removal clears that record. A Level I code missing from a release loaded with them gets the usual reason, such as no rate listed; `level_i_rows_filtered` is reserved for releases loaded or left without them.
- **Uploads.** A comma-separated file the operator makes from their AMA file ([below](#uploading-ama-descriptions)); a problem names the line only, never its content. Uploaded descriptions are searched with CMS's where CPT content is shown. For a code the file has, they are labeled AMA and shown instead of CMS's ([ADR 0068](adr/0068-cms-cpt-descriptions.md)); a code no CMS fee schedule loaded for the date lists is shown as "Not priced by Medicare" and never estimated ([search](search.md#searching)). Upload a file for each year you have: the date of service uses its year's edition, else the newest before it, else the oldest. Of two files of one edition, the newer one is shown for each code and description type.
- **Removal.** One action, after the Admin types `remove all CPT content`, deletes bulk jobs whose input lines, or 835 service lines as paid or as submitted, carry a Level I code or modifier, uploaded descriptions, web lookup findings that may hold CPT content, every lookup approval, confirmed or not, and the payment modifiers with their confirmation, at once, and withdraws the license. Ingestion then deletes rows with a CPT code or modifier in any code column of every reference table, and the archived originals, keeping filtered copies and checksums, deletes the embeddings of CPT descriptions and the words and embeddings of CMS document passages that may hold CPT content, and publishes a new pricing bundle so every instance reloads without them. Results priced with that content can no longer be replayed exactly.

### Uploading AMA descriptions

Breaking B does not read the AMA's own file layouts, because none has been checked against a real file. Convert your AMA data file to this comma-separated values (CSV) file first; the **Download a template** button on the CPT content page gives one holding only the first line.

```text
code,type,description
<code>,long,<the long description>
<code>,short,<the short description>
```

| Column | Holds |
| --- | --- |
| `code` | The five-character CPT code |
| `type` | `long`, `medium` or `short`: which of the AMA's descriptions the row holds |
| `description` | The description, 1 to 4,000 characters |

- The first line is exactly `code,type,description`, in lower case.
- One description a row: a code takes one row for each type you include.
- UTF-8 text. A description with a comma or a double quote goes in double quotes, as spreadsheet programs save it.
- At most 50 megabytes (MB) and 200,000 rows.

In a spreadsheet program, open the AMA file and make one row for each code and description type: the code, the type and that description, under the first line the template gives. Save as CSV UTF-8. On upload, enter the edition year printed on the AMA file. Breaking B keeps the descriptions it reads, with the file's name and checksum, but not the file itself, and never logs its contents.

## Dental content

The ADA publishes no license terms to accept online; it licenses CDT by agreement. CMS's license pages show only the AMA's terms (read 2026-12-16). So the Admin confirms Breaking B's own notice, and whether their ADA license covers this use is between them and the ADA.

- **Without the confirmation.** Dental rows are dropped as files are read and left out of filtered copies; a dental code on a line is refused as not enabled, and search does not list it. Passages of CMS documents and web pages with a dental code are not sent to AI, nor embedded. Web lookup reads no page of CMS's Medicare Coverage Database, which asks for this license and the AMA's ([decision 0088](adr/0088-medicare-coverage-pages.md)).
- **With it.** Dental rows load in every dataset, and their descriptions load from the physician fee schedule's relative value files. Dental content then goes wherever other codes go: the web app, the REST API, bulk results, MCP and the AI features this instance enables.
- **Withdrawal.** Dental content stops being searched, looked up and served as downloads at once, and priced within a minute, at each server's next refresh. Web lookup findings for dental codes are deleted at once. Ingestion then deletes dental rows from every reference table, descriptions, cached AI explanations and embeddings of them, embeddings of CMS passages with a dental code, and the filtered copies that keep them. Originals archived under the AMA license stay as CMS published them; they are read without their dental rows, and not served as downloads.
- **A changed notice.** When a new version of Breaking B changes the notice, dental content is off until an Admin confirms the new one.
- **Upgrading.** Data loaded before the license checklist kept dental rows; the upgrade removes them, and the filtered copies that may hold them, which are downloaded again at the next check while CMS still lists them. A published release whose archived copy is gone is downloaded again the same way.

Every dental row of the relative value files has status R, I or N and no relative values, and CMS's national payment amount files have none, so the physician fee schedule leaves a dental service to the contractor ([physician fee schedule](payment-systems/physician-fee-schedule.md#how-breaking-b-prices-it)). Outpatient Addendum B and the ambulatory surgical center (ASC) addenda publish rates for dental procedures, which are priced as their other rows are.

## Where CPT content never goes

- Logs, metrics and traces, licensed or not: their attributes come from allowlists, and a failed command writes exception types, never messages. Tests send a Level I-shaped code through pricing, search, questions, MCP, CSV and EDI uploads, an Admin's description upload and a supplied release file, and search them all ([telemetry](specification/operations.md#telemetry), CPT-07)
- Notices and layout reports, without a license. Reports on a file that may hold CPT content show no values at all
- The repository, its tests, samples and documentation, or container images
- An AI model or web search, unless an Admin confirms the license permits it

## X12 transactions

Electronic data interchange (EDI) claims and remittances use X12 formats. X12 states that "All X12 work products are copyrighted", including its implementation guides, and that using them, or using the X12 standard in a software product, needs an X12 license; it also prohibits use of its products with artificial intelligence ([X12 intellectual property use policy](https://x12.org/products/ip-use), read 2026-12-09).

Breaking B accepts no X12 license and uses no source or tool that needs one: no implementation guides, data dictionaries, schemas, code lists or sample files, and no parser, library or mapping that bundles X12 definitions. Its EDI reader cites public CMS and Medicare contractor companion guides, other public CMS documents and public X12 syntax, in its own words ([ADR 0010](adr/0010-edi-parser.md)).

## UB-04 values

The National Uniform Billing Committee's (NUBC) Official UB-04 Data Specifications Manual, which the American Hospital Association (AHA) copyrights, defines the codes of the CMS-1450 institutional claim. Breaking B does not use the manual. To read 837I outpatient claims and 835 remittances it uses these values, as CMS and Medicare contractors publish them for every provider that bills Medicare:

- Types of bill `13`, a hospital outpatient bill, and `85`, a critical access hospital's: the only institutional bills it prices (`CLM05-1`; Claims Processing Manual, chapter 25, form locator 4, and chapter 4, section 250.2, and the CMS-1450 crosswalks of First Coast and CGS).
- The revenue code's form, four digits, and, on a critical access hospital's bill, whether it starts with `096`, `097` or `098`, which the manual gives for a clinician's service: checked, never kept (`SV201`; chapter 25, form locator 42, chapter 4, section 250.2, and CGS's crosswalk).
- Qualifier `NU`, a revenue code on a remittance line, which is never matched to a priced line (`SVC01-1`; CMS's 835 companion guide).

The sources are listed in [bulk pricing and EDI](bulk-and-edi.md#sources-and-field-rules). Breaking B commits no list of UB-04 codes. The code editor files, which hold UB-04 content, load only under the license CMS shows for them ([license pages](#license-pages)).

## For contributors

Use Level II codes in anything committed, other than dental codes. A [check](development.md#guards) blocks CPT-shaped and dental-shaped strings. Files you are licensed for stay in `data/licensed/`, which the hooks never let you commit. Coding agents read them only to learn layouts and pricing rules, with CPT content masked ([ADR 0034](adr/0034-licensed-file-layouts.md)), and the licensed tier's tests report counts only.

Developers who need CPT content to build and test can apply to the AMA's [CPT Developer Program](https://www.ama-assn.org/practice-management/cpt/cpt-developer-program), which offers new organizations a royalty-free development license (read 2026-12-09). Its content stays out of the repository like any other.

## Related

- [Data pipeline](data-pipeline.md)
- [Dataset inventory](reference/dataset-inventory.md)
- [Security specification](specification/security.md)
