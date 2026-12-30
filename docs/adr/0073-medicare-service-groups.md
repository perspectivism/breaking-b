# 0073: Everyday names find codes through Medicare's service groups

- **Status:** Accepted
- **Date:** 2026-12-25
- **Affected scope:** SRCH-01, SRCH-02, SRCH-04, CPT-02, CPT-06, CPT-09, ING-20

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

Search must find codes by everyday terms (SRCH-01). It matched codes and descriptions only, so "office visit" and "e/m" did not list the office visit codes, whose descriptions say neither. A biller looks for those codes more than for any other.

The Centers for Medicare & Medicaid Services (CMS) publishes a group for each Healthcare Common Procedure Coding System (HCPCS) code: the Restructured BETOS Classification System (RBCS), with names such as "Office E&M - New" (evaluation and management). Its file on `data.cms.gov` lists codes of both levels, with no descriptions.

## Considered options

1. **A list of codes for each everyday name, kept in this repository.** It would commit Current Procedural Terminology (CPT) codes, and someone would have to keep it right.
2. **Search by meaning only.** It needs artificial intelligence (AI), and AI use of CPT content, to find these codes.
3. **CMS's groups, with a short list of everyday names for them.** CMS keeps the codes; the repository holds names only.

## Decision outcome

Option 3, decided by the maintainer.

- **The groups are a dataset, `service-groups`,** read through the site's data catalog as the taxonomy crosswalk is ([ADR 0043](0043-catalog-discovery.md)). Only a code's current group is loaded. No price uses it.
- **Everyday names are a list in the code** (`ServiceGroups.cs`): "office visit", "er visit", "knee brace", "ekg", "cervical rfa", "mri knee", "ear tubes", "tsh". A search that is one of them lists those groups' codes right after an exact code or a code's start, the likeliest group first, each group under its name. A name narrower than its groups, such as "flu shot" for the vaccine groups, lists only their codes whose description names it. CMS's short descriptions abbreviate, so such a name says how they write it: "cervical rfa" is the nerve destruction codes that say "cerv" or "c/t". Words beside a name, as in "knee brace hinged", narrow its groups to the descriptions that have them; when none does and no other description has the whole search, the groups are listed whole. CPT codes stay when only Level II descriptions have the words, since CPT descriptions abbreviate. Where a group also holds rarer services with lower codes, the usual one comes first: the standard electrocardiogram for "ekg". Any other search also finds codes whose group's name has its words, after the descriptions that have them.
- **What a name means is confirmed, not recalled.** Plain words that CMS's description also says, abbreviated or in full, such as "nail trimming", rest on that description. For the others, pages of CMS or the National Library of Medicine (NLM), read 2026-12-30, use the name for the service: CMS's coverage pages for [facet joint interventions](https://www.cms.gov/medicare-coverage-database/view/lcd.aspx?LCDId=38803) (medial branch block, radiofrequency ablation, denervation), [epidural steroid injections](https://www.cms.gov/medicare-coverage-database/view/lcd.aspx?lcdid=39240), [surgical treatment of nails](https://www.cms.gov/medicare-coverage-database/view/lcd.aspx?lcdid=33833), [vertebral augmentation](https://www.cms.gov/medicare-coverage-database/view/lcd.aspx?lcdid=38737) (kyphoplasty), [joint arthroplasty](https://www.cms.gov/medicare-coverage-database/view/lcd.aspx?lcdid=39911), [actinic keratosis](https://www.cms.gov/medicare-coverage-database/view/ncd.aspx?NCDId=129), [benign skin lesions](https://www.cms.gov/medicare-coverage-database/view/lcd.aspx?lcdid=34938) (moles, warts), [chemodenervation](https://www.cms.gov/medicare-coverage-database/view/lcd.aspx?lcdid=33458), [vascular studies](https://www.cms.gov/medicare-coverage-database/view/lcd.aspx?LCDId=33627), [knee injections](https://www.cms.gov/medicare-coverage-database/view/article.aspx?articleId=56157), [nerve conduction studies](https://www.cms.gov/medicare-coverage-database/view/article.aspx?articleId=56619) and [urine drug testing](https://www.cms.gov/medicare-coverage-database/view/lcd.aspx?LCDId=34645); and NLM's [abbreviations](https://medlineplus.gov/appendixb.html), [breast lump removal](https://medlineplus.gov/ency/article/002918.htm), [pulmonary function tests](https://medlineplus.gov/ency/article/003853.htm), [sleep studies](https://www.ncbi.nlm.nih.gov/books/NBK563147/), [nuclear stress test](https://medlineplus.gov/ency/article/007201.htm), [ACL reconstruction](https://medlineplus.gov/ency/article/007208.htm), [birth control](https://medlineplus.gov/birthcontrol.html) (IUD), [blood counts](https://medlineplus.gov/bloodcounttests.html) (CBC), [bone density tests](https://medlineplus.gov/ency/article/007197.htm) (DEXA, DXA), [bunion removal](https://medlineplus.gov/ency/article/002962.htm), [C-section](https://medlineplus.gov/ency/article/002911.htm), [D and C](https://medlineplus.gov/ency/article/002914.htm), [diskectomy](https://medlineplus.gov/ency/article/007250.htm), [ear tubes](https://medlineplus.gov/ency/article/003015.htm), [EGD](https://medlineplus.gov/ency/article/003888.htm), [feeding tubes](https://medlineplus.gov/ency/article/002937.htm), [heart bypass](https://medlineplus.gov/ency/article/002946.htm) (CABG), [heart catheterization](https://medlineplus.gov/ency/article/003419.htm), [Holter monitors](https://medlineplus.gov/ency/article/003877.htm), [lithotripsy](https://medlineplus.gov/ency/article/007113.htm), [liver function tests](https://medlineplus.gov/ency/article/003436.htm), [PICC lines](https://medlineplus.gov/ency/patientinstructions/000461.htm), [shingles](https://medlineplus.gov/shingles.html) (zoster), [spinal fusion](https://medlineplus.gov/ency/article/002968.htm) (arthrodesis), [spinal tap](https://medlineplus.gov/ency/article/003428.htm), [TAVR](https://medlineplus.gov/ency/article/007684.htm), [tetanus vaccines](https://medlineplus.gov/tetanusdiphtheriaandpertussisvaccines.html) (Td, Tdap), [thoracentesis](https://medlineplus.gov/ency/article/003420.htm), [transthoracic echocardiogram](https://medlineplus.gov/ency/article/003869.htm) (TTE) and [vasectomy](https://medlineplus.gov/ency/article/002995.htm). A new name needs the same.
- **A group only finds a code.** Whether the code is in effect on the date, and its description, come from the code's own files. For a date before the first release of the groups, that release is read. CMS's current release is titled January 2025, so a new instance loads the newest release that has begun with this year's files, whatever year its title names. The same holds for every dataset whose releases apply by month or quarter until the next.
- **CPT rows need the CPT license.** CMS's catalog calls the file a government work and shows no license page with it (read 2026-12-25), but its report says the American Medical Association (AMA) owns CPT. So the definition says `amaLicense`: CPT rows are dropped as the file is read unless CPT content is kept and the license an Admin accepted for CMS's other files holds. They load once it does, go when CPT content is removed, and are listed only where CPT codes are shown. [ADR 0046](0046-level-one-rows-of-directly-linked-files.md) ties a file's CPT rows to the license page CMS shows for its path; this file has none.

### Consequences

- Good: "office visit" lists the office visit codes, with or without AI, and CMS keeps the groups current.
- Good: the groups also find codes by words their descriptions abbreviate or lack, such as "wheelchair accessories".
- Bad: without the CPT license, "office visit" lists only Level II codes.
- Bad: an everyday name the list lacks finds only what its words match, and a group CMS renames is not found by its everyday name until the list follows.

## Related

- [Search](../search.md)
- [Data licensing](../data-licensing.md#terms-of-each-source)
- [ADR 0043: data catalog discovery](0043-catalog-discovery.md)
- [ADR 0046: CPT rows of directly linked files](0046-level-one-rows-of-directly-linked-files.md)
