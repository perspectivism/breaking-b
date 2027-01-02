# Dataset inventory

Every Centers for Medicare & Medicaid Services (CMS) dataset and reference Breaking B needs, by release. For the datasets built so far, the generated [inventory](../reference/dataset-inventory.md) is authoritative. Locations were opened on 2026-12-08; nothing else is claimed as verified unless the table says so. Payment rules are in the payment system documents under [Related](#related).

## Contents

- [How to read the tables](#how-to-read-the-tables)
- [Shared reference data](#shared-reference-data)
- [Release R1](#release-r1)
- [Release R2](#release-r2)
- [Release R3](#release-r3)
- [Formats and effective dates](#formats-and-effective-dates)
- [Parameters](#parameters)
- [Electronic claim references](#electronic-claim-references)
- [Licensed artifacts](#licensed-artifacts)
- [Gaps](#gaps)
- [Related](#related)

## How to read the tables

- **Route** is how CMS links the file: _direct_, or _license page_ for CMS's American Medical Association (AMA) click-through page. The route never decides permission (CPT-09).
- **CPT** says whether the file holds Current Procedural Terminology (CPT) content: _no_ and _some_ were checked by the shape of the codes in the file; _yes_ is expected from CMS's description, with the file unopened.
- **Terms** are recorded for the R1 datasets, the shared codes and ZIP codes, the Census Bureau's ZIP code areas, and the shortage areas ([evidence](../data-licensing.md#terms-of-each-source)). Every other file stays `held` under ING-20 until its own are.

## Shared reference data

| Dataset | Location | Cadence | Route | CPT |
| --- | --- | --- | --- | --- |
| Healthcare Common Procedure Coding System (HCPCS) Level II codes and modifiers | [Quarterly update](https://www.cms.gov/medicare/coding-billing/healthcare-common-procedure-system/quarterly-update) | Quarterly | Direct | Codes no: 8,929 codes and 389 modifiers in January 2027, all Level II shaped. Descriptions unknown: the layout says they can be the AMA's |
| ZIP code to contractor and locality | [Fee schedules](https://www.cms.gov/medicare/payment/fee-schedules) | Quarterly | Direct | No |
| ZIP codes that need the four-digit extension | Same page | Updated November 17, 2026 | Direct | No. Not loaded: the same 584 as the ZIP code file flags |
| ZIP Code Tabulation Areas (ZCTAs) by county, from the Census Bureau ([decision 0041](../adr/0041-zip-code-areas.md)) | [2020 relationship files](https://www2.census.gov/geo/docs/maps-data/data/rel2020/zcta520/) | Not stated; the 2020 file is dated 2021-12-09 | Direct, plain text separated by ` | ` | No |
| Medicare Provider and Supplier Taxonomy Crosswalk ([decision 0043](../adr/0043-catalog-discovery.md)) | The [data.cms.gov catalog](https://data.cms.gov/data.json), one entry for each release | When it changes; 9 releases, October 2021 to August 2026 (read 2026-12-13) | Direct, comma-separated | No CPT. Its taxonomy codes are the National Uniform Claim Committee's ([data licensing](../data-licensing.md#terms-of-each-source)) |
| Hospital Enrollments ([decision 0044](../adr/0044-hospitals-outside-the-impact-file.md)) | The [data.cms.gov catalog](https://data.cms.gov/data.json), one entry for each release | Monthly; 46 releases, November 2022 to November 2026 (read 2026-12-13) | Direct, comma-separated | No |
| Preventive services without cost sharing ([decision 0052](../adr/0052-preventive-services.md)) | [Medicare Preventive Services](https://www.cms.gov/medicare/prevention/prevntiongeninfo/medicare-preventive-services/mps-quickreferencechart-1.html) (MLN006559), one web page for each service; the rules are in the Claims Processing Manual, chapter 18 | As revised | Direct, web pages | Yes, on some pages; Level II codes are built in |

Layout notes:

- HCPCS records are shorter than the documented 320 characters. The coverage indicator is at position 230.
- The ZIP layout omits position 22 and the meanings of the payment indicator at 23, and gives one field's length as 53 where its positions make 52. The rural indicator is at 15.

## Release R1

| Dataset | Location | Cadence | Route | CPT |
| --- | --- | --- | --- | --- |
| Durable medical equipment, prosthetics, orthotics and supplies ([rules](../payment-systems/dmepos.md)) | [Fee schedule](https://www.cms.gov/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule) | Quarterly; 2027 not listed | Direct | No |
| Ambulance ([rules](../payment-systems/ambulance.md)) | [Public use files](https://www.cms.gov/medicare/payment/fee-schedules/ambulance/ambulance-fee-schedule-public-use-files) | Yearly | Direct | No |
| Part B drugs ([rules](../payment-systems/part-b-drugs.md)) | [Pricing files](https://www.cms.gov/medicare/payment/part-b-drugs/asp-pricing-files) | Quarterly, with corrections to earlier quarters | Direct since 2021; license page for 2005 to 2020 | Some: 32 of 918 rows in October 2026 |
| Seasonal vaccines ([rules](../payment-systems/part-b-drugs.md#influenza-and-covid-19-vaccines)) | The same page | Yearly, from August; seasons before 2026-2027 only as PDF files | Direct | All |
| Vaccine administration ([rules](../payment-systems/vaccine-administration.md)) | [Vaccine pricing](https://www.cms.gov/medicare/payment/part-b-drugs/vaccine-pricing), one file for COVID-19 vaccines and one for the others | Yearly; 2027 out | Direct | COVID-19 file: one code; the other: no from 2026 |

## Release R2

| Dataset | Location | Cadence | Route | CPT |
| --- | --- | --- | --- | --- |
| Physician relative values ([rules](../payment-systems/physician-fee-schedule.md)) | [Relative value files](https://www.cms.gov/medicare/payment/fee-schedules/physician/pfs-relative-value-files) | Quarterly (`RVU26A` to `RVU26D`, `RVU27A`) | Direct | Yes |
| Physician national payment amounts | [National payment file](https://www.cms.gov/medicare/payment/fee-schedules/physician/national-payment-amount-file) | `PFREV26A` to `PFREV26D` and `PFREV27A` listed | Direct | Yes |
| Anesthesia conversion factors ([rules](../payment-systems/anesthesia.md)) | [Anesthesiologists center](https://www.cms.gov/medicare/payment/fee-schedules/physician/anesthesiologists-center) | Yearly; 2027 out | Direct | No |
| Anesthesia base units | Same page | Last posted 2022 | Direct | Yes |
| Clinical laboratory ([rules](../payment-systems/clinical-lab.md)) | [Files](https://www.cms.gov/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files) | Quarterly (`26CLABQ1` to `26CLABQ4`) | License page, linked from each quarter's page | Yes: 2,195 of 2,243 rows in the fourth quarter of 2026 |
| Coding edits: procedure pairs | [Procedure to procedure edits](https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-procedure-procedure-ptp-edits) | Quarterly | License page; quarterly changes direct | Yes |
| Coding edits: unit limits | [Medically unlikely edits](https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-medically-unlikely-edits) | Quarterly; revisions end in `_R` or `_R1` | Direct | Yes |
| Coding edits: add-on codes | [Add-on code edits](https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-add-code-edits) | Quarterly; new format since the second quarter of 2026 | Direct | Yes |
| Shortage area ZIP codes | [Physician bonuses](https://www.cms.gov/medicare/payment/physician-bonuses-health-professional-shortage-areas-hpsas) | Yearly; 2026 latest | Direct | No |

The [coding edit questions and answers](https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-faq-library) settle EDI-14: adjudication indicator 1 applies a unit limit per claim line. Indicators 2 and 3 sum a code's units for the same provider or supplier, patient and date; above the limit, every unit on the current claim is denied. Some limits are confidential.

## Release R3

| Dataset | Location | Cadence | Route | CPT |
| --- | --- | --- | --- | --- |
| Ambulatory surgical center rates ([rules](../payment-systems/asc.md)) | [Rates and addenda](https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-payment-rates-addenda) | Quarterly | October 2026 direct; older through the license page | Yes |
| ASC final rule rates ([rules](../payment-systems/asc.md#release-files)) | Each year's [OPPS/ASC final rule page](https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-regulations-and-notices/cms-1850-fc), from 2027 | Yearly | Through the license page | Yes |
| ASC device and procedure pairs ([rules](../payment-systems/asc.md#pass-through-devices)) | [ASC code pairs](https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc-payment/asc-code-pairs) | January, with additions in later quarters; 2027 not listed | Through the license page | Yes |
| ASC wage index ([rules](../payment-systems/asc.md#release-files)) | Each year's [OPPS/ASC final rule page](https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-regulations-and-notices/cms-1850-fc) | Yearly | Direct link; the 2027 archive nests ZIP files | No |
| Hospital outpatient rates ([rules](../payment-systems/opps.md)) | [Quarterly addenda](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates) | Quarterly | A page for each quarter's addendum, its file through CMS's license page | Addendum B yes; A lists payment groups, not codes; Q not read |
| Hospital outpatient rule addenda J, M and R, and the facility-specific impact file ([rules](../payment-systems/opps.md#release-files)) | Each year's [OPPS/ASC final rule page](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices/cms-1850-fc) | Yearly | Addenda through CMS's license page; the impact file a direct link | Addenda J and M yes; R and the impact file no |
| Hospital outpatient drug cost statistics ([rules](../payment-systems/opps.md#release-files)) | Each year's [OPPS/ASC final rule page](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices/cms-1850-fc), from 2027 | Yearly | Through CMS's license page | Yes |
| Hospital prior-year and special wage indexes ([decision 0090](../adr/0090-yearly-wage-index-lists.md)) | Each year's annual policy files page, such as [2027's](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/annual-policy-files/2027) | Yearly | Direct link | No |
| Inpatient wage index tables 3 and 4A ([decision 0044](../adr/0044-hospitals-outside-the-impact-file.md)) | Each fiscal year's IPPS final rule page, such as [FY 2027's](https://www.cms.gov/medicare/payment/prospective-payment-systems/acute-inpatient-pps/fy-2027-ipps-final-rule-home-page); hospital outpatient pricing uses them only for a hospital the impact file leaves out | Yearly | Direct link; the FY 2027 archive holds each table under two names, the same bytes | No |
| Outpatient Provider Specific File ([rules](../payment-systems/opps.md#release-files)) | [Parquet format](https://www.cms.gov/medicare/payment/prospective-payment-systems/provider-specific-data-public-use-parquet-format): each quarter's archive holds the outpatient file (`OPSF`); the [text format](https://www.cms.gov/medicare/payment/prospective-payment-systems/provider-specific-data-public-use-text-format) was last seen for October 2025 | Quarterly | Direct link | No |

## Formats and effective dates

File types are those in the archives opened; "unopened" means no file was read.

| Dataset | Files | Which release prices a date of service |
| --- | --- | --- |
| HCPCS codes | txt, xlsx; layout included | The quarter; within it, each record carries its own dates |
| ZIP codes (five and nine digits) | txt, xlsx; layouts included | The file for that year, updated quarterly, each update replacing the last ([chapter 15](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c15.pdf), 20.1.5, part 1). End-of-year files are listed for 2018 to 2026. Contractors keep [a file for each year](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c01.pdf), from which it is inferred that an update covers the year from January 1 (chapter 1, 10.1.1.1). They give Kansas as EK and WK, and Missouri as EM and WM, read as KS and MO, which the equipment files use for the same ZIP codes |
| Durable medical equipment | csv, pdf, txt, xlsx; layouts included | The quarter; each release is a complete replacement |
| Ambulance | csv, xlsx | The calendar year |
| Part B drugs | csv, xls | The quarter, in its latest revision |
| Seasonal vaccines | csv, xlsx | August 1 to July 31; a row's notes can give it a later first day |
| Vaccine administration | csv, xlsx; 2026's COVID-19 file only xlsx | The calendar year |
| ASC device and procedure pairs | csv, xlsx | The calendar year, all its files together; each row carries its own dates |
| Anesthesia factors | csv, xlsx | The calendar year |
| Shortage areas | xlsx | The calendar year |
| Clinical laboratory | csv, pdf, txt, and xls or xlsx; layout included | The quarter; within it, each row carries its own effective date |
| Physician, coding edits, surgical center, wage index | Unopened | Expected by quarter or year; not confirmed |
| Hospital outpatient addenda A and B | csv (A) and txt (B) read | The quarter |
| Hospital outpatient rule addenda and impact file | csv read | The calendar year of the rule |
| Outpatient Provider Specific File | parquet | The quarter onward; each record carries its own effective and termination dates |
| Hospital outpatient drug cost statistics, prior-year and special wage indexes | csv read | The calendar year of the rule |
| Inpatient wage index tables 3 and 4A | txt (tab-separated) read; xlsx unopened | The OPPS calendar year of the fiscal year's number |
| Hospital Enrollments | csv read | The month onward |

## Parameters

| Parameter | Value | Source |
| --- | --- | --- |
| Part B deductible, 2026 | $283 | [CMS fact sheet](https://www.cms.gov/newsroom/fact-sheets/2027-medicare-parts-b-premiums-deductibles) |
| Part B deductible, a new year | Loaded each fall ([decision 0078](../adr/0078-yearly-values-from-documents.md)) | The Federal Register notice of Part B premiums and deductible |
| Part B deductible, 2027 | $292 | [MM14683](https://www.cms.gov/files/document/mm14683-medicare-deductible-coinsurance-premium-rates-cy-2027-update.pdf) |
| Part B coinsurance, 2027 | 20 percent | MM14683 |
| Inpatient deductible, 2026 | $1,736 | The same fact sheet |
| Inpatient deductible, 2027 (caps outpatient copayments) | $1,776 | MM14683 |
| Laboratory travel allowance, a new year's rate per mile | Loaded when CMS issues it (decision 0078) | CMS's [transmittals](https://www.cms.gov/medicare/regulations-guidance/transmittals) |
| Sequestration | 2 percent of Medicare's payment, through September 30, 2033: the order for a fiscal year begins in April, and covers the first 6 months of 2033's | [Budget office report for fiscal year 2027](https://www.whitehouse.gov/wp-content/uploads/2026/04/FY_2027_BBEDCA_Sequestration.pdf), which still says 5 months, and [H.R. 1520](https://www.govinfo.gov/content/pkg/BILLS-119hr1520enr/html/BILLS-119hr1520enr.htm), section 308, which made it 6 |
| Claim filing limit | One calendar year after the service, with exceptions | [Claims Processing Manual, chapter 1](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c01.pdf), section 70 |

Not yet read at a primary source: where sequestration falls in the order of adjustments.

## Electronic claim references

Permitted sources under EDI-04, from CMS's [companion guide index](https://www.cms.gov/medicare/coding-billing/electronic-billing/medicare-fee-for-service-compainion-guides):

| Transaction | Identifier | Guide read |
| --- | --- | --- |
| 837 professional | 005010X222A1 | [CMS standard guide 10.0](https://www.cgsmedicare.com/pdf/edi/837p_compguide.pdf), August 2026, from contractor CGS |
| 837 institutional | 005010X223A2 | [CMS standard guide 10.0](https://www.cgsmedicare.com/pdf/edi/837I_compguide.pdf), August 2026, from CGS (partly read) |
| 835 | 005010X221A1 | [CMS standard guide 8.0](https://www.cgsmedicare.com/pdf/edi/835_compguide.pdf), August 2026, from CGS |
| 837, both | 5010 | [CMS coordination of benefits guide 5.6](https://www.cms.gov/files/document/coordination-benefits-agreement-coba-companion-guide-health-insurance-portability-and-accountability.pdf), 2022 |

The CGS guides say they are for conducting Medicare business only. Breaking B cites them for field rules and copies no text.

**837 professional.** Found: charges, modifiers, units, minutes against units, place of service, service dates, facility ZIP code, provider taxonomy and claim levels. Not found yet: a statement of the procedure code's position, the qualifier that marks a line's service date, and the fields for the patient's residence and an ambulance pickup point, which price equipment and ambulance lines ([what is kept](../adr/0009-upload-privacy.md#which-zip-code)).

**835.** Found: claim status, adjustment group codes and several qualifiers. **Not found in the guides: which fields hold the charge, the payment and the adjustment amounts.** Three contractors share one CMS template without them, and CMS's draft guide for drug price negotiation refunds gives them refund meanings. CMS's [Claims Processing Manual, chapter 22](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c22.pdf) names CLP04 as the payment to the provider and says positive adjustments reduce payment. No charge or service-line amount was found there. The maintainer has since allowed other public CMS documents as sources ([open items](../open-items.md#decisions)). G1 read them: the [835 flat file](https://www.cms.gov/medicare/billing/electronicbillingeditrans/downloads/835-flatfile.pdf) names every element, the 2004 revision of chapter 22 crosswalks the paper remittance to the 835, and Transmittals 1318 and 2739 name the allowed amount, the deductible, the coinsurance and sequestration ([835 field rules](../bulk-and-edi.md#835-field-rules)). CMS's 835 companion guide 3.0 gives the qualifier values that apply to Medicare. The CGS 835 guide above could not be fetched again in G1.

## Licensed artifacts

The licensed tier needs two sets of terms accepted before its files are downloaded: the [CMS license page](https://www.cms.gov/license/ama) text with the copyright line 1995 to 2025, and those of First Coast. `scripts/dev/fetch-licensed.sh --terms-accepted` downloads every file the licensed tier reads into the local `data/licensed/` folder, which git ignores, and keeps a file only if its SHA-256 matches [`scripts/dev/licensed-files.tsv`](../../scripts/dev/licensed-files.tsv). That list records each file's path, address and hash; every address was read from its publisher's page and matched on 2026-12-16, or for chapter 4 and the code editor files on 2026-12-17 and the vaccine and ASC pair files on 2026-12-18. The files are the physician relative value and national payment amount files of 2026 and 2027, the 2010 to 2022 anesthesia base units, the 2026-2027 seasonal vaccine limits, the 2026 and 2027 vaccine administration rates, the 2026 clinical laboratory quarters, the October 2026 and January 2027 coding edit tables, the 2026 and 2027 outpatient and ambulatory surgical center (ASC) addenda and wage indexes, the 2026 ASC device and procedure pairs, a Provider Specific File, First Coast's 2026 Florida fees, chapters 4, 12 and 23 of the Medicare Claims Processing Manual, and the October 2026 Integrated Outpatient Code Editor data files. Chapter 4 and the code editor files also need CMS's joint license for CPT and UB-04 data accepted.

## Gaps

1. Terms of the R2 and R3 files (ING-20), and whether CMS's license text covers the files it links directly.
2. Older license links use `/apps/ama/license.asp?file=`, which ING-21 does not name. CMS redirects the one tested to the current license page, with the same terms.
3. How far back each page lists releases, and how each file states its publication date.
4. Locality configuration and the county to statistical area crosswalk (GEO-03). ZIP centroid, county and contractor fee schedule sources are proposed in [Phase A questions](phase-a-questions.md), not confirmed.

## Related

- Payment systems: [ambulance](../payment-systems/ambulance.md), [ambulatory surgical centers](../payment-systems/asc.md), [anesthesia](../payment-systems/anesthesia.md), [clinical laboratory](../payment-systems/clinical-lab.md), [durable medical equipment](../payment-systems/dmepos.md), [hospital outpatient](../payment-systems/opps.md), [Part B drugs](../payment-systems/part-b-drugs.md), [physician fee schedule](../payment-systems/physician-fee-schedule.md), [vaccine administration](../payment-systems/vaccine-administration.md)
- [Open items](../open-items.md)
- [Phase A questions](phase-a-questions.md)
- [Spec 2, section 30](../../specs/02-application/spec.md#30-open-questions-to-resolve-in-phase-a)
