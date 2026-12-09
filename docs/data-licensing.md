# Data licensing

What Breaking B may download, keep and show. This is a description of the software, not legal advice.

## Contents

- [Two kinds of code](#two-kinds-of-code)
- [Without a license](#without-a-license)
- [Terms of each source](#terms-of-each-source)
- [License pages](#license-pages)
- [Where CPT content never goes](#where-cpt-content-never-goes)
- [For contributors](#for-contributors)
- [Related](#related)

## Two kinds of code

The Centers for Medicare & Medicaid Services (CMS) prices services by Healthcare Common Procedure Coding System (HCPCS) codes:

- **Level II** codes are published by CMS.
- **Level I** codes are Current Procedural Terminology (CPT), which the American Medical Association (AMA) licenses.

A new installation uses Level II only. Choosing CPT content, and accepting its license, arrives with the [administration pages](specification/roadmap.md).

## Without a license

| A file that | Is |
| --- | --- |
| Holds no CPT content | Downloaded, archived and used whole |
| Holds some, or might, and its terms permit retrieval | Read without its CPT rows. Only the filtered copy is archived, with the checksums of both |
| Needs a license accepted | Listed, not downloaded |

Without a license, a row is kept only if its code has the shape of Level II. A code of neither shape holds the release, and nothing of it is archived. The archived copy keeps only the fields that are loaded, because notes can quote CPT content. Two datasets are filtered:

- [Part B drugs](reference/dataset-inventory.md#part-b-drugs) holds codes of both levels.
- [HCPCS codes](reference/dataset-inventory.md#hcpcs) holds Level II codes, but its layout says descriptions can be the AMA's. A description with a word that looks like a CPT code is left out.

CMS's manuals quote CPT codes too. Breaking B keeps [only the passages found free of them](data-pipeline.md#cms-documents). Once CPT content is enabled, it will also read [payment modifiers](adr/0021-payment-modifiers.md) from them.

CMS's list of codes for the physician self-referral law is never used as a source of CPT codes or prices: it covers only some services.

## Terms of each source

Every source definition records what its terms allow: retrieve, store, use, and serve the file itself to users. It also records where the terms are, when they were read, and the words they rest on. The [inventory](reference/dataset-inventory.md) shows each.

How a file is linked never decides. A source without verified terms is not downloaded. Before each download Breaking B reads the terms page again; if the recorded words are gone, the release is held.

The datasets so far rest on CMS's statement that its site "is a public domain web site" ([Link to us](https://www.cms.gov/about-cms/web-policies-important-links/about-website/link-to-us), read 2026-12-08). That does not extend to CPT content on it.

## License pages

CMS puts some files behind a page that shows the AMA's license. Breaking B reads the text on that page and downloads the file only if an Admin has accepted exactly that text. One acceptance covers every file that shows it; a changed text must be accepted again. The file's address must be on `www.cms.gov` under `/files/`. Agents and automation never accept.

## Where CPT content never goes

- Logs, notices and layout reports, without a license. Reports on a file that may hold CPT content show no values at all
- The repository, its tests, samples and documentation, or container images
- An artificial intelligence model or web search, unless an Admin confirms the license permits it

## For contributors

Use Level II codes in anything committed. A [check](development.md#guards) blocks CPT-shaped strings. Files you are licensed for stay in `data/licensed/`, which the hooks never let you commit.

## Related

- [Data pipeline](data-pipeline.md)
- [Dataset inventory](reference/dataset-inventory.md)
- [Security specification](specification/security.md)
