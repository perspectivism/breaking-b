# Coding edits (ENG-10)

How the National Correct Coding Initiative (NCCI) edits affect Medicare Part B claims, how Breaking B reads the Centers for Medicare & Medicaid Services (CMS) tables, and what it does with them. **Status: implemented in Spec 2 C3** for practitioner, ambulatory surgical center (ASC), outpatient hospital and durable medical equipment (DME) supplier claims; what each family covers is in [rule coverage](../reference/rule-coverage.md#every-payment-system).

## Contents

- [Sources](#sources)
- [Tables](#tables)
- [Effects CMS documents](#effects-cms-documents)
- [How Breaking B applies them](#how-breaking-b-applies-them)
- [Check completeness](#check-completeness)
- [A code's own edits](#a-codes-own-edits)
- [Limits](#limits)
- [Entry points](#entry-points)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-12.

| Ref | Source |
| --- | --- |
| S1 | [Medicare NCCI procedure-to-procedure (PTP) edits](https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-procedure-procedure-ptp-edits) |
| S2 | [Medicare NCCI medically unlikely edits (MUEs)](https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-medically-unlikely-edits-mues) |
| S3 | [Medicare NCCI add-on code edits](https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-add-code-edits) |
| S4 | [NCCI Policy Manual for Medicare, 2027, chapter I](https://www.cms.gov/files/document/medicare-ncci-2027-policy-manual-ch1.pdf) |
| S5 | [NCCI Policy Manual for Medicare, 2027, introduction](https://www.cms.gov/files/document/medicare-ncci-2027-policy-manual-introduction.pdf) |
| S6 | [Medicare NCCI frequently asked questions](https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/medicare-ncci-faq-library), Medically Unlikely Edits, question 4, retrieved 2026-12-12 |
| S7 | [How to Use NCCI Tools](https://www.cms.gov/outreach-and-education/medicare-learning-network-mln/mlnproducts/downloads/how-to-use-ncci-tools.pdf), retrieved 2026-12-18 |
| S8 | [NCCI Policy Manual for Medicare, 2027, all chapters](https://www.cms.gov/files/document/medicare-ncci-2027-full-policy-manual.pdf), retrieved 2026-12-18 |
| S9 | [Transmittal 2259](https://www.cms.gov/regulations-and-guidance/guidance/transmittals/2019downloads/r2259otn.pdf), modifiers XE, XP, XS and XU on either code of a PTP edit, retrieved 2026-12-18 |
| S10 | [CMS booklet on the separate-service modifiers](https://www.cms.gov/files/document/mln1783722-proper-use-modifiers-59-xe-xp-xs-xu.pdf), MLN1783722, retrieved 2026-12-18 and 2026-12-26 |
| S11 | [Medicare Claims Processing Manual, chapter 23](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c23.pdf), 20.9.1, part 1, instructions for codes with modifiers, retrieved 2026-12-19 |
| S12 | [Integrated Outpatient Code Editor (I/OCE) specification v27.3](https://www.cms.gov/medicare/coding-billing/outpatient-code-editor-oce/quarterly-release-files), 4.1, 4.2 and 5, retrieved 2026-12-17 |
| S13 | [Date Span Requirements on Claims](https://med.noridianmedicare.com/web/jddme/claims-appeals/claim-submission/date-span-requirements-on-claims) (Noridian, DME MAC for jurisdictions A and D; updated 2025-06-10), retrieved 2026-12-27 |
| S14 | [2026 Jurisdiction List for DMEPOS HCPCS Codes](https://files.palmettogba.com/palmetto/providers.nsf/Files/DMEPOS_Jurisdiction_List.pdf/$FILE/DMEPOS_Jurisdiction_List.pdf) (CMS, October 2026; Palmetto GBA's copy), retrieved 2026-12-27 |

## Tables

CMS posts each table quarterly. Every table holds Current Procedural Terminology (CPT) content, so each file needs the American Medical Association (AMA) license CMS shows for its path, even where the page links the file directly ([data licensing](../data-licensing.md)). The [source definitions](../../data/sources/) record each layout.

| Dataset | Table | Form |
| --- | --- | --- |
| `ncci-ptp-practitioner` | PTP edits for practitioners and ASCs | Four text files a quarter, each a part of one table ([parts](../data-pipeline.md)) |
| `ncci-ptp-outpatient-hospital` | PTP edits for outpatient hospitals | The same |
| `ncci-mue-practitioner` | MUEs for practitioner and ASC services | One comma-separated file a quarter |
| `ncci-mue-dme-supplier` | MUEs for DME supplier services | The same |
| `ncci-mue-outpatient-hospital` | MUEs for outpatient hospital services | The same |
| `ncci-add-on` | Add-on code edits | One fixed-width text file, posted only when it changes |

A PTP row has a column one code, a column two code, effective and deletion dates, a modifier indicator and a rationale. A row deleted on its effective date was never in effect. An MUE row has a code, its units and an MUE adjudication indicator (MAI). An add-on row has the add-on code, its type, a primary code (none where the contractor defines them), dates and notes.

## Effects CMS documents

- **PTP (S4, section E; S5):** when both codes of a pair are reported for one beneficiary on one date by the same provider, the column two code is denied. A modifier indicator of 0 means no modifier bypasses the edit; 1 means an NCCI PTP-associated modifier may, where the clinical circumstances justify it; 9 is used for pairs deleted on their effective date, so never in effect, and Breaking B applies no such row. The associated modifiers that are Healthcare Common Procedure Coding System (HCPCS) Level II are the anatomic modifiers and XE, XP, XS and XU; the others are nine CPT modifiers: the one for a distinct service, which S10 defines, and eight S10 lists with it (S11 and the I/OCE's own list name the same nine). For dates of service from July 1, 2019, XE, XP, XS and XU bypass an edit from either code (S9, S10). Chapter 23, effective June 3, 2025, says so of every associated modifier, and that the same anatomic modifier on both codes does not bypass the edit unless one of them has another associated modifier too (S11, 20.9.1, part 1.A).
- **MUE (S4, section V; S6):** with MAI 1, units on a claim line above the MUE deny every unit on the line. With MAI 2 or 3, the units of the code reported by the same provider or supplier for the same beneficiary on the date of service are summed, across claims, and above the MUE every unit of the code on the current claim is denied. A contractor may bypass an MAI 3 edit on evidence that the units were provided and necessary. CMS keeps some MUE values confidential.
- **MUE for a range of dates (S4, section V):** the units on a claim line are divided by the number of days from its first date to its last, rounded to the nearest whole number and then compared. DME MACs take some supplies only with a range of dates: nutrition by tube or vein and its supply kits, and diabetic test strips and lancets (S13).
- **Patient:** PTP and MUE denials cannot be billed to the beneficiary, and an Advance Beneficiary Notice cannot be used (S5).
- **Add-on codes (S4, sections R and W):** an add-on code is "rarely eligible" for payment alone, and "if an edit prevents payment of the primary procedure code, the AOC shall not be paid" (AOC is add-on code). Type 1 lists every acceptable primary code; for type 2 the contractor lists them; type 3 lists some, and the contractor may accept others.

## How Breaking B applies them

- **Which table.** A payment system names the edit setting its claims go to: DME and supplies use the DME supplier MUEs and no PTP or add-on code edits, so their lines list only the MUE check. Where the supplier MUE of an item is 0 and the practitioner one is not, as for casts, splints, pessaries and lenses inserted in an office, no DME MAC takes the item: the practitioner tables apply, as on the practitioner's claim to an A/B MAC. They also apply to the 20 items of the DMEPOS fee schedule that have a practitioner MUE and that S14 does not list, such as implants and parts of heart pumps: "Any other codes not listed as DME MAC only or dual DME MAC/Part B MAC jurisdiction shall be considered to be A/B MAC (Part B) only jurisdiction". Without a place of service, that MUE check is `partially_checked` with `mue_table_assumed`. Insulin for a pump and a pharmacy's fees use the supplier MUEs too, since their claims go to a DME MAC ([drugs](part-b-drugs.md#insulin-for-a-pump)), since MUEs apply to claims sent to A/B and DME MACs (S5). ASC claims use the practitioner tables (S5, S7; S8 calls the MUEs "Practitioner/ASC"). A hospital outpatient line uses the tables for hospitals: every service the [outpatient system](opps.md) prices, a laboratory test, a prosthetic or an orthotic on the same claim, a critical access hospital's too ([critical access hospitals](critical-access.md#equipment-braces-and-supplies)), and what the physician fee schedule pays the hospital, such as therapy ([hospital patients](physician-fee-schedule.md#hospital-patients)): since 2006 the code editor applies the edits to therapy claims at most sites paid by A/B MACs (S5). Every other line uses the practitioner tables, so where a line has a hospital estimate and a practitioner's beside it, each is tested against its own. A supplier can bill other drugs to a DME MAC as well, such as immune globulin given at home ([MLN3191598](https://www.cms.gov/files/document/mln3191598-intravenous-immune-globulin-items-services.pdf)), and the request does not say which contractor is billed: where the DME supplier MUE would decide a drug line's units otherwise, its MUE check is `partially_checked` with `mue_table_assumed`.
- **When.** Before the reductions and other rules across lines, as claims processing does: a denied line takes no part in ranking ([ADR 0036](../adr/0036-coding-edits.md)).
- **Which lines.** The other lines of the request on the same date of service and of the same provider: a line with another practitioner type, or an assistant at surgery's line (AS or a confirmed assistant modifier), is another provider's. At an ASC the center, the practitioner who operates there and a supplier, such as a laboratory, each bill a claim of their own, so each one's lines are checked only with its own. The lines of one 837P claim are told apart by the provider type their rendering provider's taxonomy gives ([837P files](../bulk-and-edi.md#837p-files)); two providers of one type are taken as one. Anesthesia is the exception, in the next point. A line without an estimate is still on the claim; a line whose code or modifier is not valid on its date is not. In an uploaded 837P file, a date of service MUE also counts the lines of earlier claims for the same patient and billing provider ([claims linked in a file](../bulk-and-edi.md#claims-linked-in-a-file)).
- **Anesthesia beside its operation.** A PTP edit denies anesthesia given by the physician who operates (S8, chapter II). An anesthesia payment modifier (AA, AD, QK, QX, QY or QZ) says that someone else gave it, so the operation does not deny that line. A service included in anesthesia, such as a visit that day, is denied only when the request has no operation that day; with one, the service can be the surgeon's, and the operation's own edits decide.
- **A hospital's claim.** PTP edits compare the lines of one claim with the same date of service (S12, 4.1). A request is one claim per hospital, so those are the lines with the same CMS Certification Number (CCN). S12 lists the same nine CPT modifiers and the same Level II ones, and only the column two code is rejected. A line an edit denies is left out of the rest of the claim, as the code editor ignores rejected and denied lines (S12, 5.3 to 5.6): it packages nothing, makes no comprehensive or composite payment, and takes no place in the [multiple procedure discount](opps.md#multiple-procedures). S12 names the edits it makes itself; that a line over its MUE, which the contractor denies, is left out in the same way is this project's reading.
- **PTP.** For a line in column two of a pair in effect on the day: indicator 0 denies it; indicator 1 denies it unless either line carries an associated modifier, other than an anatomic one both carry. LT on one line and RT on the other bypass the edit; LT on both does not (`ptp_denied_same_modifier`), but LT on both with XS on one does. Before June 3, 2025, an anatomic modifier only on the column one line, or the same one on both, leaves the edit undetermined, and before July 1, 2019, so does any associated modifier only on the column one line. The CPT ones are read from S10 into two lists an Admin confirms ([decision 0021](../adr/0021-payment-modifiers.md)); the one for a distinct service counts from the dates XE, XP, XS and XU do. Until both lists are confirmed, a CPT modifier on either line, with nothing else that bypasses the edit, leaves it undetermined; after, one in neither list bypasses nothing (S11). The column one line is paid.
- **MUE.** By the indicator, per line or per date of service. A denial needs the published limit, the units and the code on the request; nothing else. Units above the limit on the request alone are denied whatever other claims add. With the earlier claims of an uploaded file, units above the limit are denied on the later claim for a supplier's or a hospital's claims, whose billing provider is the one the edit is for; for a practitioner's claims the file's rendering provider is not read, and one billing provider can bill for several clinicians, so the finding is undetermined and the amounts are before edits.
- **MUE for a range of dates.** An uploaded 837P file gives a line's first and last date, so its units are divided by its days, as are those of earlier claims. The worksheet, the REST API and a bulk CSV give one date. There, nutrition, supply kits, test strips and lancets above the limit are not denied: the amounts stand, and the finding `mue_days_needed` says how many days the claim line must cover, under **Attention** and beside the rate. Thirty daily supply kits, for example, need a line that covers 30 days. Rounding can let a slightly shorter range pass. Continuous passive motion devices also need a range (S13), but their limit is a number of days, so it is compared as it is.
- **Both sides at an ASC.** Surgical MUEs assume a bilateral procedure is billed as one unit with a CPT modifier; an ASC bills each side as a unit (S8, chapter III). No source read says how the edit then counts them, so an ASC's surgical units above the limit, but no more than twice it, are left undetermined: `contractor_dependent`, with the finding `mue_both_sides_undetermined`, and the amounts are before edits.
- **Denied.** The fee schedule amount stands. The allowed amount, Medicare's payment and the patient's responsibility are $0, with a trace step that cites the edit's row, a label at the top of the estimate, and the charge not compared.
- **Add-on codes.** A primary code is looked for on the same date. When edits deny every listed primary code on the claim and the add-on code is type 1, it is denied too, and so is an add-on code that depends on it. Otherwise the check gives a finding and no amount changes: without any primary code on the date, CMS says "rarely", not never, and for types 2 and 3 the contractor may accept a code CMS does not list. The estimate's **Attention** and the worksheet line then say that the code is paid only with a primary code. Until 2027, G2211 is also denied when every visit it goes with is billed with the CPT modifier for a separate visit ([visit complexity](physician-fee-schedule.md#how-breaking-b-prices-it)).
- **Findings.** Each check lists what it found: the edit, the lines it concerns, the release and the row ([API reference](../reference/api.md)). A check that ran and found nothing says "No published edit matched the checks performed."
- **Memory.** The edits are held in memory with the bundle: 21.1 mebibytes (MiB) for the practitioner PTP edits of a quarter and 16.7 for the hospital ones, as measured in [ADR 0036](../adr/0036-coding-edits.md). Quarters share the pairs they have in common.
- **The row cited.** A pair is stored once, and its row is that of the first file loaded with it. When that is another quarter's file, the source names the release it is from ([ADR 0086](../adr/0086-coding-edit-pairs-stored-once.md)).

## Check completeness

Each practitioner, ASC and hospital line lists the three families, and each DME supplier line the MUE family alone, as `checked`, `partially_checked` or `skipped`, with the reason codes of [EXP-08](../../specs/02-application/spec.md) ([reason codes](../reference/reason-codes.md)):

| Case | Status and reason | Amounts |
| --- | --- | --- |
| No release for the date or setting | `skipped`, `no_dataset_for_date_or_setting` | Before edits (PTP, MUE) |
| The table waits for its license; CPT content is off | `skipped`, `cpt_content_disabled` | Before edits (PTP, MUE) |
| The table waits for its license; CPT content is on | `skipped`, `source_authorization_missing` | Before edits (PTP, MUE) |
| Loaded without its Level I rows, with a Level I line on the claim | `partially_checked`, `level_i_rows_filtered` | Before edits |
| No MUE for the code | `partially_checked`, `not_published_by_cms`, with "No published MUE was found for this code; CMS keeps some MUE values confidential." | Unchanged |
| Date of service MUE not exceeded | `partially_checked`, `requires_claim_history`: other claims may add units | Unchanged |
| The same, counted with earlier claims in an uploaded file | `partially_checked`, `requires_claim_history`; the finding `mue_day_linked` names the claims and lines | Unchanged |
| Exceeded only with a practitioner's earlier claims in the file | `partially_checked`, `requires_claim_history`; the finding `mue_day_linked_undetermined` | Before edits |
| A claim in an uploaded file whose patient or billing provider could not be matched reliably | adds `claims_not_linked` to a date of service MUE | As above |
| Type 2 or 3 add-on code without a listed primary code | `partially_checked`, `contractor_dependent` | Unchanged |
| Every primary code found is denied, but the table lacks its Level I rows and a Level I line is on the claim | `partially_checked`, `level_i_rows_filtered` | Before edits |
| G2211 beside a separate visit, before an Admin confirms the lists that decide it | `partially_checked`, `modifier_rule_unconfirmed` | Before edits |
| PTP modifier not settled | `partially_checked`, `modifier_rule_unconfirmed` | Before edits |
| Estimate as of a reference date | adds `nearest_prior_release` | As above |

Missing add-on data leaves the amounts as they are (ENG-11): an add-on code edit changes an amount only through the denial of a primary code, which the claim shows as its own finding, or for G2211 through the modifier of its visit.

## A code's own edits

Once a worksheet line has a code and a date of service, it lists the code's own edits for that date in each setting that pays for it (CODE-07), from the same tables: the MUE, per claim line or per day by its MAI, with CMS's rationale; and, for every setting but a DME supplier's, whether it is an add-on code, its type and the primary codes CMS lists, under **Primary codes**. Each names its table, release and row, or why it is not known, with the reasons above. They are reference information and change no amount: the priced line's checks decide. The REST API and the Model Context Protocol (MCP) tool return them with the line's required inputs (`edits` in the [API reference](../reference/api.md)).

PTP pairs are not listed per code: a code can have thousands, and one matters only with the other code on the claim, which pricing checks. Level I codes and primary codes are shown only while CPT content is enabled (CPT-09), and only on a channel that serves it (CPT-10): elsewhere a Level II add-on code's Level I primary codes are left out, with the note `level_i_not_served`.

## Limits

- For hospital claims, the code editor denies an add-on code without its primary code only for some services, such as drug administration (edit 106; S12, 4.2). Breaking B does not read those lists: the finding says the primary code is missing, and the amount stays.
- A [critical access hospital's](critical-access.md) clinicians are held to the hospital unit limits, as the policy manual says for type of bill 85x, and to the hospital code pair edits, which it does not say ([open items](../open-items.md), 107). The lines of its claim are seen together, each practitioner's apart from another's and from what the hospital is paid its cost for: a claim often has a visit twice, once as the hospital's and once as its clinician's. Claims from other facilities the outpatient system does not pay are not priced, so no edits apply.
- Units on claims Breaking B cannot see are not counted. In an uploaded file, earlier claims for the same patient and billing provider are counted, in file order; later claims are not, as claims processing would not have them yet.
- In an uploaded file, a practitioner's claims are not denied across claims, since the rendering provider is not read ([open items](../open-items.md)).
- Whether a modifier is clinically justified is not checked: an associated modifier that can bypass the edit is taken to do so, as claims processing does.
- XE, XP, XS, XU and the CPT modifier for a distinct service on an evaluation and management service, or on weekly radiation treatment management, are to be processed as if absent (S11, 20.9.1, part 1.B). Those codes are CPT codes no list Breaking B reads identifies, so the modifier is taken to bypass the edit.
- Evidence: no independent official reference for a priced claim with an edit was found, so the rules are [unverified](../accuracy.md); the tests use made-up codes and edits.

## Entry points

Against the canonical list in [Spec 2 section 3](../../specs/02-application/spec.md#3-canonical-entry-points):

- **Edits evaluated:** the worksheet (EP-02), CSV, 837P and 837I uploads (EP-03, EP-04; an 837I claim uses the tables for hospitals, and only 837 files link claims, since a CSV has no patient or provider fields), the REST API (EP-07) and the MCP server (EP-08), all through one engine. A code's own edits (CODE-07) show on the worksheet line and in the REST and MCP required inputs.
- **Edit tables loaded:** scheduled and requested ingestion (EP-09) of CMS's files (EP-10), shown in the catalog (EP-17). Files with Level I rows wait for an Admin's license acceptance on the CPT content page (EP-06), where an Admin also confirms the payment modifiers (ADR 0021).
- **Not affected:** search (EP-01) lists no edits; _Ask about this price_ (EP-05) sees the checks only as part of a priced result; web lookups (EP-11) supply no edits; deployment, Grafana, database access, mapping packs and AI setup (EP-12 to EP-16) do not touch them.

## Open questions

1. How an anatomic modifier only on the column one code, or the same one on both codes, was processed before June 3, 2025: S11 states the rule from that date, and no earlier source read does.

## Related

- [ADR 0036: Coding edits in memory](../adr/0036-coding-edits.md)
- [ADR 0086: Each coding edit pair is stored once](../adr/0086-coding-edit-pairs-stored-once.md)
- [Data pipeline](../data-pipeline.md)
- [Payment systems](README.md)
- [Pricing engine](../specification/pricing-engine.md)
