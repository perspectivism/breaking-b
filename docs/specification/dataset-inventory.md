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
| Preventive services without cost sharing | [Claims Processing Manual, chapter 18](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c18.pdf), section 1.2 | As revised | Direct | Yes; a manual table, not a data file |

Layout notes:

- HCPCS records are shorter than the documented 320 characters. The coverage indicator is at position 230.
- The ZIP layout omits position 22 and the meanings of the payment indicator at 23, and gives one field's length as 53 where its positions make 52. The rural indicator is at 15.

## Release R1

| Dataset | Location | Cadence | Route | CPT |
| --- | --- | --- | --- | --- |
| Durable medical equipment, prosthetics, orthotics and supplies ([rules](../payment-systems/dmepos.md)) | [Fee schedule](https://www.cms.gov/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule) | Quarterly; 2027 not listed | Direct | No |
| Ambulance ([rules](../payment-systems/ambulance.md)) | [Public use files](https://www.cms.gov/medicare/payment/fee-schedules/ambulance/ambulance-fee-schedule-public-use-files) | Yearly | Direct | No |
| Part B drugs ([rules](../payment-systems/part-b-drugs.md)) | [Pricing files](https://www.cms.gov/medicare/payment/part-b-drugs/asp-pricing-files) | Quarterly, with corrections to earlier quarters | Direct since 2021; license page for 2005 to 2020 | Some: 32 of 918 rows in October 2026 |

## Release R2

| Dataset | Location | Cadence | Route | CPT |
| --- | --- | --- | --- | --- |
| Physician relative values ([rules](../payment-systems/physician-fee-schedule.md)) | [Relative value files](https://www.cms.gov/medicare/payment/fee-schedules/physician/pfs-relative-value-files) | Quarterly (`RVU26A` to `RVU26D`, `RVU27A`) | Direct | Yes |
| Physician national payment amounts | [National payment file](https://www.cms.gov/medicare/payment/fee-schedules/physician/national-payment-amount-file) | `PFREV27A` listed | Not checked | Yes |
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
| ASC wage index ([rules](../payment-systems/asc.md#release-files)) | Each year's [OPPS/ASC final rule page](https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-regulations-and-notices/cms-1850-fc) | Yearly | Direct link; the 2027 archive nests ZIP files | No |
| Hospital outpatient rates ([rules](../payment-systems/opps.md)) | [Quarterly addenda](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates) | Quarterly | A page for each quarter's addendum, its file through CMS's license page | Addendum B yes; A lists payment groups, not codes; Q not read |
| Hospital outpatient rule addenda J, M and R, and the facility-specific impact file ([rules](../payment-systems/opps.md#release-files)) | Each year's [OPPS/ASC final rule page](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices/cms-1850-fc) | Yearly | Addenda through CMS's license page; the impact file a direct link | Addenda J and M yes; R and the impact file no |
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
| Anesthesia factors | csv, xlsx | The calendar year |
| Shortage areas | xlsx | The calendar year |
| Clinical laboratory | csv, pdf, txt, and xls or xlsx; layout included | The quarter; within it, each row carries its own effective date |
| Physician, coding edits, surgical center, wage index | Unopened | Expected by quarter or year; not confirmed |
| Hospital outpatient addenda A and B | csv (A) and txt (B) read | The quarter |
| Hospital outpatient rule addenda and impact file | csv read | The calendar year of the rule |
| Outpatient Provider Specific File | parquet | The quarter onward; each record carries its own effective and termination dates |
| Inpatient wage index tables 3 and 4A | txt (tab-separated) read; xlsx unopened | The OPPS calendar year of the fiscal year's number |
| Hospital Enrollments | csv read | The month onward |

## Parameters

| Parameter | Value | Source |
| --- | --- | --- |
| Part B deductible, 2026 | $283 | [CMS fact sheet](https://www.cms.gov/newsroom/fact-sheets/2027-medicare-parts-b-premiums-deductibles) |
| Part B deductible, 2027 | $292 | [MM14683](https://www.cms.gov/files/document/mm14683-medicare-deductible-coinsurance-premium-rates-cy-2027-update.pdf) |
| Part B coinsurance, 2027 | 20 percent | MM14683 |
| Inpatient deductible, 2026 | $1,736 | The same fact sheet |
| Inpatient deductible, 2027 (caps outpatient copayments) | $1,776 | MM14683 |
| Sequestration | 2 percent of Medicare's payment; under current law, until partway through 2033 | [Budget office report for fiscal year 2027](https://www.whitehouse.gov/wp-content/uploads/2026/04/FY_2027_BBEDCA_Sequestration.pdf) |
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

The licensed tier needs two sets of terms accepted before its files are downloaded: the [CMS license page](https://www.cms.gov/license/ama) text with the copyright line 1995 to 2025, and those of First Coast. The files were downloaded that day to the local `data/licensed/` folder. Agents never open them.

| Needed for | File | SHA-256 |
| --- | --- | --- |
| Accuracy tests | `pfrev26d-posted-08-25-2026.zip` | `4a6130bcceb35932cb5fb22966108c5b844fa5e87de8b1c5a9e7b3cb5cdfb85f` |
| Accuracy tests | `pfrev27a-posted-11-12-2026.zip` | `08e97cbc29fbc5e80b6bc5f2151b73531adedc9c4d392179575ec7beb2880c02` |
| R2 coding edits | `add-code-edits-medicare-effective-10012026.zip` | `5db57504bfb8c1c4d45b901506ba4ac6a9c8990523cfec42ae253e095c041465` |
| R2 coding edits | `medicare-ncci-2026-q4-hospital-ptp-edits-ccioph-v323r0-f1.zip` | `fdf7651190e17f601e9a7112ea9a3107d078469c3bb49a42a79785afc4e83fe6` |
| R2 coding edits | `medicare-ncci-2026q4-hospital-ptp-edits-ccioph-v323r0-f2.zip` | `5f39fb6295824ad7199a10eb97c91d478def1ad1a06052dda4879c25efd7004f` |
| R2 coding edits | `medicare-ncci-2026q4-hospital-ptp-edits-ccioph-v323r0-f3.zip` | `e323c7c723c9a8ba67e01e6c82f695e2e605877f1404b4d9a02e133c16b685a9` |
| R2 coding edits | `medicare-ncci-2026q4-hospital-ptp-edits-ccioph-v323r0-f4.zip` | `0e731c4c0f5a2150d1c7d9fced946f2ac06421a538b7a78fc093bf17eb64912b` |
| R2 coding edits | `medicare-ncci-2026q4-practitioner-ptp-edits-ccipra-v323r0-f1.zip` | `40adc15de0b5cf9470f874b4a0183a2edb285783f2c1c3db35ab27e1a0b032e2` |
| R2 coding edits | `medicare-ncci-2026q4-practitioner-ptp-edits-ccipra-v323r0-f2.zip` | `e0c916cc5b0bf1b7d1dea454a02f024fa1f8b8c819da0f86f144ab1d6ff5343d` |
| R2 coding edits | `medicare-ncci-2026q4-practitioner-ptp-edits-ccipra-v323r0-f3.zip` | `79024324e5f2ac9666a5183c9b256a79cd217f1c495d0f69d53c2a1b9d98b208` |
| R2 coding edits | `medicare-ncci-2026q4-practitioner-ptp-edits-ccipra-v323r0-f4.zip` | `028a6d91e27ab177a70f125db22f3f3e898f66345852e7f5470e2065796ef545` |
| R2 coding edits | `medicare-ncci-q1-2027-dme-supplier-services-mue-table.zip` | `bdac9f4b77896c495bd7294d4b919f9436cf8d2767abf399973980f9e8a913c1` |
| R2 coding edits | `medicare-ncci-q1-2027-facility-outpatient-hospital-services-mue-table.zip` | `bd0b790581eace654995a0db9bd3f534236ec3b1736cf8d0079dd1f3aadd00d3` |
| R2 coding edits | `medicare-ncci-q1-2027-hospital-ptp-edits-ccioph-v330r0-f1.zip` | `fe917b48b47d8b1254e132fc7cd9cafc9c32fe7fe7ada9a0c51e0f09698f2473` |
| R2 coding edits | `medicare-ncci-q1-2027-hospital-ptp-edits-ccioph-v330r0-f2.zip` | `ee5292c2f4bafec0e170f09529b678ef656e5b4eec6652adf2f9fb735033abca` |
| R2 coding edits | `medicare-ncci-q1-2027-hospital-ptp-edits-ccioph-v330r0-f3.zip` | `1b824e24925787ca8c477da850b9d4ba839bb21c66a803ad4aa5119f7260b3ff` |
| R2 coding edits | `medicare-ncci-q1-2027-hospital-ptp-edits-ccioph-v330r0-f4.zip` | `7e563fe2d7ce2c702d6103daafd77daa4f71a73f52e1598cf34d81b977e36039` |
| R2 coding edits | `medicare-ncci-q1-2027-practitioner-ptp-edits-ccipra-v330r0-f1.zip` | `87e0e6af5deff55cd7b6eb54d4c1e8e0c9a21d381d0d2eb66bfcb6813e41ffe3` |
| R2 coding edits | `medicare-ncci-q1-2027-practitioner-ptp-edits-ccipra-v330r0-f2.zip` | `a1f660174121ac659b0418f572fd14034f5f656e4e2451dec011bf970a688566` |
| R2 coding edits | `medicare-ncci-q1-2027-practitioner-ptp-edits-ccipra-v330r0-f3.zip` | `e0710c82170c28d363987216a8716fafef008b262b741b4df8fb4bfe005d538e` |
| R2 coding edits | `medicare-ncci-q1-2027-practitioner-ptp-edits-ccipra-v330r0-f4.zip` | `5d4740595fb731b26c1aea3ff921ee940396c8a4858df04e40faf44110454e62` |
| R2 coding edits | `medicare-ncci-q1-2027-practitioner-services-mue-table.zip` | `dae4b7a1c31c9932bfb49f60fffdd8f823f65735b8b92f4561aad5e68476fcc9` |
| R2 coding edits | `medicare-ncci-q1-add-code-edits-120126.zip` | `3646c34b45598bafa58fd89245ce1647f214b4691f0672f1f666e4d5329702d9` |
| R2 contractor fees (First Coast) | `mpfsdb-fl03-c-2026.zip` | `869ab4d5cdc6ff85c1721d9e02ebde8119a7067577846aaceb0a7079f55b9ce5` |
| R2 contractor fees (First Coast) | `mpfsdb-fl04-c-2026.zip` | `637e13309ab0a46b831bdc37be31385def77aae4387dd3a88371cae7a9d1e916` |
| R2 contractor fees (First Coast) | `mpfsdb-fl99-c-2026.zip` | `b661527160e44040a1a3bc075cc1d10bd44eff006d8a324b05ac94d01d28ea75` |
| R2 pricing | `2010anesbase.zip` | `19bd4115f854e04b3bbc9f2fa59ea70f623e78762e93bd4996896d8536e5817b` |
| R2 pricing | `2011anesbasefin.zip` | `4d94a38083e2e40096ca9e04c20628dc688cd1a0da13c3afc96e0c59b0b6aeb9` |
| R2 pricing | `2012anesbasefin.zip` | `ee7059f2ae7d03707883c9b681e17917073d6a1c76cf0181d7519cdadc993d35` |
| R2 pricing | `2013-anesthesia-baseunits-cpt.zip` | `763ed13d679f96506d587593a924cdfb63b2811c29ea347c1e78895c6a767c1c` |
| R2 pricing | `2014-anesthesia-baseunits-cpt.zip` | `67651ec3b982745a7920afeacb6c4f3e8daa30974ff543d4e1c73282407a36ab` |
| R2 pricing | `2018-anesthesia-baseunits-cpt.zip` | `d4aaeb4822174e78870a7daf837f98f7d31294981fa28e9cd246cc33499babb6` |
| R2 pricing | `2022-anesthesia-base-units-cpt-code.zip` | `3fbb43abb6ef2f4ba7680995c94572d7cc69f503a1c123264565223b2e2502d1` |
| R2 pricing | `26clabq4.zip` | `d6d0de8539519cc52dd51faaff53e6fbc008d38a03c528b0e351658e31b688f3` |
| R2 pricing | `rvu26a.zip` | `91b9bdd5459bc4c19d4f8203410b29a672db37def2e70f01ef627b8b18fc7482` |
| R2 pricing | `rvu26d-updated-08-26-2026.zip` | `521ff0f4ecbf13b5d99dc1dc04d9f82e5361e55c6b4b6b3033043598bf8406e6` |
| R2 pricing | `rvu27a-updated-11-24-2026.zip` | `745572a3d3aa15c4aa05c0e281303d71cc1fec57aef3c08902dc41058ebbf6e6` |
| R3 pricing | `October-2026-OPPS-Addendum-B.zip` | `2fc507a1fa6715eb2c702049a18912a33017003606550f61345ae1b48b00bf5b` |
| R3 pricing | `april-2026-asc-approved-hcpcs-code-payment-rates.zip` | `a52356caf444dbf2102e0a277214fdb47313763a3b93671e82432670cc03263e` |
| R3 pricing | `january-2026-asc-approved-hcpcs-code-payment-rates.zip` | `725fdd89da62a0651b56e070ec74059901ff7174db5eb3be899d26effe64d8b3` |
| R3 pricing | `july-2026-asc-approved-hcpcs-code-payment-rates.zip` | `f2d6e0a94df507f0ed8d78672f8738cd63564dab386c087c80a1c2bbe466baee` |
| R3 pricing | `october-2026-asc-approved-hcpcs-code-payment-rates.zip` | `476285fa325f29dbac2f193f3a37a5bf5f3d286fb5cdb04dcfd4f9dc455f10a8` |
| R3 pricing (public, for the licensed tier) | `2026-asc-wage-index.zip` | `9ac99fd19aa6deaaf8d51ee3d0069c03b04ee3a4bf035b5b85ba9a12e5da7564` |
| R3 pricing (public, for the licensed tier) | `2027-asc-wage-index.zip` | `e818e7212a96b5c6213a7f0b6034a3a519e6e0d6c79a871c6b4699284ac76964` |
| R3 contractor ASC fees (First Coast) | `asc-fl-oct-2026.xlsx` | `b1b4fd934acc5d891e27864cdd75169694e22c299bd9c82e526bb67aba5da3df` |

## Gaps

1. Terms of the R2 and R3 files (ING-20), and whether CMS's license text covers the files it links directly.
2. Older license links use `/apps/ama/license.asp?file=`, which ING-21 does not name. CMS redirects the one tested to the current license page, with the same terms.
3. How far back each page lists releases, and how each file states its publication date.
4. Locality configuration, the county to statistical area crosswalk (GEO-03), and the parenteral and enteral nutrition fees. ZIP centroid, county and contractor fee schedule sources are proposed in [Phase A questions](phase-a-questions.md), not confirmed.

## Related

- Payment systems: [ambulance](../payment-systems/ambulance.md), [ambulatory surgical centers](../payment-systems/asc.md), [anesthesia](../payment-systems/anesthesia.md), [clinical laboratory](../payment-systems/clinical-lab.md), [durable medical equipment](../payment-systems/dmepos.md), [hospital outpatient](../payment-systems/opps.md), [Part B drugs](../payment-systems/part-b-drugs.md), [physician fee schedule](../payment-systems/physician-fee-schedule.md)
- [Open items](../open-items.md)
- [Phase A questions](phase-a-questions.md)
- [Spec 2, section 30](../../specs/02-application/spec.md#30-open-questions-to-resolve-in-phase-a)
