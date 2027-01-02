# 0039: A hospital outpatient department is a setting, priced by the hospital's CCN and the claim

- **Status:** Accepted
- **Date:** 2026-12-12
- **Affected scope:** PS-04, PS-05, PS-06, PS-08, WS-01, WS-03, ENG-07, ENG-09, ENG-12, ENG-13, RES-04, EDI-02, EDI-07, EDI-12, MOD-03, CPT-09; E2

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

E2 prices hospital outpatient services under the Outpatient Prospective Payment System (OPPS) and imports 837I outpatient claims. PS-06 has users find the hospital by name, with its CMS Certification Number (CCN) setting the wage index including reclassifications, and a ZIP-based area wage index as a labeled fallback. The OPPS decides payment across a claim: packaging, comprehensive and composite Ambulatory Payment Classifications (APCs), and the multiple procedure discount depend on the other lines, which can span several days (ENG-09). EDI-02 identifies the hospital on an 837I by its National Provider Identifier (NPI), with the matching CCN suggested for the user to confirm. CMS publishes the hospital's wage index, rural status and CBSA in each final rule's facility-specific impact file, its 340B remedy offset status in addendum R, and its quality reporting status and NPI in the outpatient Provider Specific File, which is published only in Parquet now. CMS publishes no ZIP code to CBSA mapping; [decision 0041](0041-zip-code-areas.md) builds one from public files.

## Considered options

For the hospital: (1) a CCN, found by search; (2) an NPI; (3) a ZIP code. For the fallback: (a) the ASC wage index by CBSA, typed in; (b) a ZIP code mapped through a county crosswalk. For the claim: (i) the lines of one request, per CCN; (ii) single lines only. For an 837I's CCN: (A) the one the Provider Specific File lists for the NPI, editable in review; (B) none until the user types one.

## Decision outcome

Options 1, (a), (i) and (A).

- **Setting.** `outpatientHospital` (places of service 19 and 22) joins the settings. The OPPS applies in it to codes Addendum B lists with a status indicator other than A or Y; the physician fee schedule takes its facility rate. The engine offers the setting for any code the ASC or OPPS lists when no other input offers a setting, so a clinic visit or drug only facilities are paid for can be priced there. In it, a line the OPPS pays gets no Part B drug or laboratory estimate.
- **Hospital.** `location.ccn` takes the CCN; `POST /api/v1/hospitals/search` finds it by name, CCN or NPI in the impact file for the year of service, and the worksheet's hospital search uses it. A CCN not in that file is never priced as an average: the file leaves out children's and cancer hospitals and hospitals without claims in its base year (its layout), so one the outpatient Provider Specific File lists is priced from its record ([decision 0044](0044-hospitals-outside-the-impact-file.md); until then, not implemented), and one neither file lists is invalid. Hospital search is not an MCP tool: the spec's tool list has none, and the CCN can be passed directly.
- **Fallback.** With a CBSA and no CCN, the estimate uses the ASC wage index before reclassification, labeled `area_wage_index`, and reports the hospital's quality reporting, 340B and rural adjustments as skipped. Without either, the ZIP code's CBSA is used, labeled `cbsa_from_zip` as well ([decision 0041](0041-zip-code-areas.md)); without a ZIP code that places it, the line asks for the CCN (`missing_input`).
- **Claims.** The lines of a request with the same CCN are one claim, each keeping its date. Comprehensive APCs, observation (APC 8011), composites, conditional packaging and the multiple procedure discount are planned across it before any line is priced. A packaged line is a known $0 with `no_separate_payment` (RES-04). A line that cannot be evaluated withholds every line whose payment depends on the claim (`linked_line_unavailable`), and the rest is priced (EDI-07). Observation without a Level II visit where Level I lines may qualify, withholds the services the claim's plan decides rather than guess. Critical care packages what CMS's code editor lists, since 2027-01-02 ([decision 0049](0049-outpatient-code-editor.md)).
- **Cost sharing.** The coinsurance is the copayment's share of the rate: the adjusted copayment where it is lower and not the cap, otherwise the national one, or 20 percent where only the minimum is listed. The copayment for one line is capped at the inpatient hospital deductible.
- **2027.** The 2027 rule's changes need facts a request does not carry (340B acquisition, off-campus department, enrollment date), so a line on or after 2027-01-01 is unavailable with `not_implemented_in_release` until they are inputs. _Superseded by [decision 0053](0053-opps-2027.md): a modifier and CMS's files supply them._
- **837I.** An 837I file's lines take setting `outpatientHospital`, and the CCN the Provider Specific File lists for the billing provider's NPI on the line's date: the one CCN in effect, never one of several. The user confirms it (EDI-02): a job with a CCN found this way waits in review, which lists every claim of an 837I job with each line's CCN, and where the **Hospital CCN** column edits it, even when the upload asked for `priceAll=true`; **Price all** from review confirms it. A line without one waits for review with `missing_input`. The NPI is never kept, nor the type of bill or revenue code, which narrows [ADR 0009](0009-upload-privacy.md)'s 837I rows. An 837I claim keeps the ZIP codes an 837P claim does ([ADR 0027](0027-claim-locations.md)), since its lines can go to equipment, priced where the patient lives, and to the physician fee schedule, priced where the service was performed: the patient's state and ZIP code, and the claim's service facility (2310E), else the billing provider's. It has no pickup point and no service facility for a line. Lines held out of a request (Level I without CPT content, minutes or days, no date) withhold what they could change, since the engine cannot see them: one could be a comprehensive service, which packages all but the exclusions, or an inpatient-only procedure, which leaves its date unpaid. The engine applies the same rule to a line it cannot rate.

### Consequences

- Good: the hospital's own wage index, rural status, 340B status and quality reporting apply, from CMS's files, and the fallback says what it leaves out.
- Good: claim-level packaging is explicit per line, with known $0 amounts and the line each depends on.
- Bad: a request must hold the whole claim for its estimates to be complete; a claim split across requests is priced as separate claims.
- Bad: without CPT content most outpatient claims withhold their OPPS estimates, because most procedures are Level I.
- Bad: OPPS accuracy is not verified until an official reference is compared (PS-07).

## Related

- [OPPS payment system](../payment-systems/opps.md)
- [Bulk pricing and EDI](../bulk-and-edi.md)
- [Decision 0038: ASC pricing](0038-asc-pricing.md)
- [Decision 0040: Parquet reader](0040-parquet-reader.md)
