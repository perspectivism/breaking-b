# Data licensing

What Breaking B may download, keep and show. This is a description of the software, not legal advice.

## Contents

- [Two kinds of code](#two-kinds-of-code)
- [Without a license](#without-a-license)
- [Terms of each source](#terms-of-each-source)
- [License pages](#license-pages)
- [CPT content](#cpt-content)
- [Where CPT content never goes](#where-cpt-content-never-goes)
- [X12 transactions](#x12-transactions)
- [For contributors](#for-contributors)
- [Related](#related)

## Two kinds of code

The Centers for Medicare & Medicaid Services (CMS) prices services by Healthcare Common Procedure Coding System (HCPCS) codes:

- **Level II** codes are published by CMS.
- **Level I** codes are Current Procedural Terminology (CPT), which the American Medical Association (AMA) licenses.

A new installation uses Level II only, until an Admin chooses [CPT content](#cpt-content) and accepts its license.

**Public-use data.** CMS publishes its fee schedules, code files and manuals on a site it calls "a public domain web site" ([Terms of each source](#terms-of-each-source)). Breaking B downloads, keeps and shows that data without a license. Level II codes and their descriptions are part of it: CMS's [Alpha-Numeric HCPCS](https://www.cms.gov/medicare/coding-billing/healthcare-common-procedure-system/alpha-numeric) page offers the files with no license or license notice (read 2026-12-09), so Breaking B shows none for them. The public domain statement does not cover CPT content on the same site.

## Without a license

| A file that | Is |
| --- | --- |
| Holds no CPT content | Downloaded, archived and used whole |
| Holds some, or might, and its terms permit retrieval | Read without its CPT rows. Only the filtered copy is archived, with the checksums of both |
| Needs a license accepted, by its license page or its definition | Listed, not downloaded |

Without a license, a row is kept only if its code has the shape of Level II. A code of neither shape holds the release, and nothing of it is archived. The archived copy keeps only the fields that are loaded, because notes can quote CPT content. Two datasets are filtered:

- [Part B drugs](reference/dataset-inventory.md#part-b-drugs) holds codes of both levels.
- [HCPCS codes](reference/dataset-inventory.md#hcpcs) holds Level II codes, but its layout says descriptions can be the AMA's. A description with a word that looks like a CPT code is left out.

CMS's manuals quote CPT codes too. Breaking B keeps [only the passages found free of them](data-pipeline.md#cms-documents).

While CPT content is enabled, Breaking B also reads the [payment modifiers](adr/0021-payment-modifiers.md) from the Medicare Claims Processing Manual: chapter 23, section 50.6, names fee schedule fields with their modifiers, and chapter 12, sections 20.5, 40.2 and 40.4, names others. It keeps each rule's modifiers, the manual's words and the page where people cannot read them. An Admin checks them on the CPT content page and confirms every rule at once; pricing uses only confirmed modifiers, and only while CPT content is enabled. When a new version of a chapter names them otherwise, the confirmed list keeps pricing and the Admins get a notice until they confirm again.

CMS's list of codes for the physician self-referral law is never used as a source of CPT codes or prices: it covers only some services.

## Terms of each source

Every source definition records what its terms allow: retrieve, store, use, and serve the file itself to users. It also records where the terms are, when they were read, and the words they rest on. The [inventory](reference/dataset-inventory.md) shows each.

How a file is linked never decides. A source without verified terms is not downloaded. Before each download Breaking B reads the terms page again; if the recorded words are gone, the release is held.

The CMS datasets rest on CMS's statement that its site "is a public domain web site" ([Link to us](https://www.cms.gov/about-cms/web-policies-important-links/about-website/link-to-us), read 2026-12-08). That does not extend to CPT content on it.

First Coast's contractor-priced fees ([contractor fees](payment-systems/contractor-fees.md)) rest on its [terms of use](https://medicare.fcso.com/help-and-references/terms-use), revised July 28, 2026 and read 2026-12-16: "You may download and make copies of the content and other downloadable items displayed on this site for personal, noncommercial use only", keeping the notices; other copying needs First Coast's written permission. The revision kept them as they were, on a redesigned page whose terms Breaking B reads from its article. Its files hold CPT rows and no license page gates them, so those rows are dropped (open item 63). Deciding whether a deployment's use is Medicare, noncommercial use under these terms is the operator's responsibility.

CMS's Medicare Provider and Supplier Taxonomy Crosswalk on `data.cms.gov`, which bulk jobs read for the [provider type](bulk-and-edi.md#837p-files), rests on the same statement. Its taxonomy codes are the National Uniform Claim Committee (NUCC) code set, which the AMA copyrights; NUCC's site says commercial products using it need a license (nucc.org, read 2026-12-13). Breaking B commits no taxonomy code: tests use made-up ones, each deployment downloads the crosswalk from CMS, and the file is never offered for download. Whether a deployment's use fits NUCC's terms is the operator's responsibility (open item 86). CMS's Hospital Enrollments, also on `data.cms.gov`, rests on the same statement and holds no code set.

The Census Bureau's ZIP Code Tabulation Area (ZCTA) to county relationship file ([decision 0041](adr/0041-zip-code-areas.md)) rests on its [open government](https://www.census.gov/about/policies/open-gov.html) page, read 2026-12-12: "The U.S. Census Bureau publishes its data as open data, meaning it is freely available for use and re-use by the public." Works of the United States government have no copyright (17 U.S.C. 105).

## License pages

CMS puts some files behind a page that shows the AMA's license. Breaking B reads the text on that page, keeps it verbatim with its checksum and address, and downloads the file only if an Admin has accepted exactly that text. One acceptance covers every file that shows it; a changed text must be accepted again. The file's address must be on `www.cms.gov` under `/files/`. Agents and automation never accept.

A direct link does not establish permission (ING-20). CMS links the medically unlikely edit (MUE) and add-on code edit tables directly, though they hold CPT content, and whether its license covers them is an open question ([Phase A](specification/phase-a-questions.md), item 10). Their definitions say so (`licenseRequired`): such a file is downloaded only once an Admin has accepted the license text CMS shows for its path on the same license page, the one it shows for the procedure-to-procedure (PTP) edit files. Without it, the release waits as `held` with the reason `license`.

A license page can also cover a file that is used without one. CMS links the physician fee schedule relative value files directly, and shows its license for their path all the same; their definition lists that page without `licenseRequired` ([decision 0046](adr/0046-level-one-rows-of-directly-linked-files.md)). Such a file loads without its CPT rows, and with them once Level I content is kept and an Admin has accepted the text the page shows for it. A release loaded before that is downloaded again at the next check and loaded as a new revision. Accepting or withdrawing the license, or changing the CPT content mode, makes every dataset due at the worker's next run.

## CPT content

An Admin chooses one mode on the CPT content page or in first-run setup:

| Mode | What it does |
| --- | --- |
| None | Level II only. Needs no license |
| Download from CMS files | Keeps the CPT rows of the CMS files a license page covers |
| Upload your own | Keeps the CPT rows, as Download does, and adds descriptions from the operator's own AMA data file. Pricing still uses CMS files |

Download and Upload need the license text CMS shows, whose terms are between the operator and the AMA, accepted with every statement the page lists, none pre-checked; the acceptance records who, when, the text's checksum and an end date only if the license states one. An edition year is never an end date. The permission ends, on the server that made the change at once and on the others within 10 seconds, when the Admin withdraws it, when CMS changes the text, or when a recorded end date passes, and CPT content stops being served until the text is accepted again.

- **Channels.** The web app, the Representational State Transfer (REST) application programming interface (API), bulk results and exports, archived file downloads and the Model Context Protocol (MCP) server each serve CPT content only when the Admin turns them on. MCP also needs the MCP line of the artificial intelligence (AI) use attestation, since its clients are AI agents. Elsewhere a CPT code or modifier is refused and search leaves it out.
- **AI use.** Foundry models, MCP clients and web search each need their own confirmed line.
- **Archive.** With a license, the original file is archived beside the filtered copy, and pricing reads the original.
- **Uploads.** UTF-8 comma-separated values with the header `code,type,description`, one description a row, `type` being `long`, `medium` or `short`: at most 50 megabytes (MB) and 200,000 rows. The operator converts their AMA file to it; a problem names the line only, never its content. Uploaded descriptions are searched with CMS's, each labeled AMA, where CPT content is shown; a code no CMS fee schedule loaded for the date lists is shown as "Not priced by Medicare" and never estimated ([search](search.md#searching)). Several uploads can be kept; for each code and description type, the newest one is shown.
- **Removal.** One action, after the Admin types `remove all CPT content`, deletes uploaded descriptions, web lookup findings that may hold CPT content, every lookup approval, confirmed or not, and the payment modifiers with their confirmation, at once, and withdraws the license. Ingestion then deletes CPT rows from every reference table and the archived originals, keeping filtered copies and checksums, and publishes a new pricing bundle so every instance reloads without them. Results priced with that content can no longer be replayed exactly.

## Where CPT content never goes

- Logs, metrics and traces, licensed or not: their attributes come from allowlists, and a failed command writes exception types, never messages. Tests send a Level I-shaped code through pricing, search, questions, MCP, CSV and EDI uploads, an Admin's description upload and a supplied release file, and search them all ([telemetry](specification/operations.md#telemetry), CPT-07)
- Notices and layout reports, without a license. Reports on a file that may hold CPT content show no values at all
- The repository, its tests, samples and documentation, or container images
- An AI model or web search, unless an Admin confirms the license permits it

## X12 transactions

Electronic data interchange (EDI) claims and remittances use X12 formats. X12 states that "All X12 work products are copyrighted", including its implementation guides, and that using them, or using the X12 standard in a software product, needs an X12 license; it also prohibits use of its products with artificial intelligence ([X12 intellectual property use policy](https://x12.org/products/ip-use), read 2026-12-09).

Breaking B accepts no X12 license and uses no source or tool that needs one: no implementation guides, data dictionaries, schemas, code lists or sample files, and no parser, library or mapping that bundles X12 definitions. Its EDI reader cites public CMS and Medicare contractor companion guides, other public CMS documents and public X12 syntax, in its own words ([ADR 0010](adr/0010-edi-parser.md)).

## For contributors

Use Level II codes in anything committed. A [check](development.md#guards) blocks CPT-shaped strings. Files you are licensed for stay in `data/licensed/`, which the hooks never let you commit. Coding agents read them only to learn layouts and pricing rules, with CPT content masked ([ADR 0034](adr/0034-licensed-file-layouts.md)), and the licensed tier's tests report counts only.

Developers who need CPT content to build and test can apply to the AMA's [CPT Developer Program](https://www.ama-assn.org/practice-management/cpt/cpt-developer-program), which offers new organizations a royalty-free development license (read 2026-12-09). Its content stays out of the repository like any other.

## Related

- [Data pipeline](data-pipeline.md)
- [Dataset inventory](reference/dataset-inventory.md)
- [Security specification](specification/security.md)
