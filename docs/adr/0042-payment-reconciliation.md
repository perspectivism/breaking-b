# 0042: Payment reconciliation compares each remittance line with its estimate recalculated

- **Status:** Accepted
- **Date:** 2026-12-13
- **Affected scope:** RCN-01, RCN-02, RCN-03, RCN-04, RCN-05, EDI-04, EDI-13, BULK-05, BULK-09, ING-19, ADJ-10, SEC-01; G1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

RCN-01 to RCN-05 compare an electronic data interchange (EDI) 835 remittance advice with the estimates of the 837 job it answers, line by line, like with like, and never conclude that a payment was wrong. The 835 companion guides do not define the amount fields ([open item 21](../open-items.md#decisions)), and EDI-04 forbids the X12 implementation guide. Centers for Medicare & Medicaid Services (CMS) documents settle them: the 835 flat file names each element, chapter 22 of the Claims Processing Manual gives balancing and the paper remittance crosswalk, and two transmittals name the allowed amount, the deductible, the coinsurance and sequestration ([sources S18 to S24](../bulk-and-edi.md#sources-and-field-rules)). What remains is how to attach, match, compare and run.

## Considered options

1. **Attach the 835 to the job; match by claim control number and line; reprice each matched claim with the cost sharing the remittance reports; run in the worker.**
2. **An 835 as a job of its own, matched to any of the owner's jobs.** Matching across jobs widens what one upload can reach, and a job's results expire on their own schedule.
3. **Compare the reported payment with the estimate as priced.** The estimate's deductible is a scenario, the remittance's is a fact, so the payments differ whenever the scenario does: not like with like.

## Decision outcome

Option 1.

- **Attaching.** `POST /api/v1/jobs/{id}/remittances` attaches an 835 to the owner's 837P or 837I job in review, waiting, pricing or complete, up to 10 files (a design value). The file streams through the 835 reader and only the [fields listed](0009-upload-privacy.md#decision-outcome) are kept, as protected health information (PHI) where they could identify someone; a keyed digest with the job's upload key keeps one copy of the same bytes, as for a repeated upload. A CSV job has no claim control number from a claim file, so it takes none. The web app adds an 835 with every 837 file it answers as one job ([ADR 0070](0070-payment-check.md)).
- **Running.** Each attach, and each new cutoff, queues the reconciliation; a worker runs it only once the job is complete, under a lease with renewals and attempts like a job's, after any waiting job. A lease names the reconciliation's run, which **Delete reconciliation** ends, and file numbers are never reused in a job, so a worker or file reader of a deleted reconciliation cannot write into the next one. The autoscaler counts waiting reconciliations with waiting jobs.
- **Matching.** A remittance claim answers the job claim whose control number its patient control number repeats, only when one claim on each side has it. Lines pair by the code and modifiers the claim gave (`SVC06` when Medicare changed them, else `SVC01`), the charge, and the date when the remittance gives one, only when neither line could pair with another. A claim Medicare paid again after taking the payment back is matched to the payment that replaced it, by the day each was paid; one not replaced is listed once, as taken back ([details](../bulk-and-edi.md#payment-reconciliation)). Uncertain matches are listed without a comparison (RCN-02).
- **Comparison.** Each matched claim is priced again with the deductible (group PR, reason 1) and coinsurance (PR, 2) the remittance reports for each line, through the same engine: Medicare's payment is the allowed amount less both, then the payment factors and sequestration, so the trace shows each step and its source. A line paid $0 that reports neither, denied or not, does not say that the patient owes nothing, so no payment is estimated for it. The reported allowed amount (`B6`) is compared with the estimated one, and the line payment (`SVC03`) with the recalculated Medicare payment, within one cent (a design value: CMS's Pricer and Breaking B can round a step differently by a cent; [open items 82 and 85](../open-items.md#decisions)). A known $0 compares its payment against $0. An 837I line compares only the hospital's estimates. A line with an estimate per setting or qualifying Alternative Payment Model (APM) participant status is compared with each, and needs review when the verdict differs between them (ADJ-10).
- **What cannot be interpreted.** Claim Adjustment Reason Code (CARC) descriptions are X12's, so only codes CMS documents carry a meaning: PR 1, PR 2, 253, and OA 23, what another insurer's payment took off Medicare's. After another insurer, what Medicare owes is outside the scope, so only the allowed amount is compared. A line needs review when its adjustments do not balance its charge and payment, when Medicare changed its code or units, when the units it reports billed are not the priced line's, or when anything other than the deductible, coinsurance and sequestration reduces the payment below the allowed amount; the message leaves out the one adjustment whose amount alone brings the charge down to the allowed amount. Claim-level adjustments are never allocated to lines. For adjustments, the allowed amounts are still compared, and the payment is not, with the reason; with no allowed amount reported, the payment is not compared either, and for a line whose adjustments do not balance, neither amount is. Provider-level adjustments stay with the transaction's total payment.
- **Publication cutoff.** `PUT .../reconciliation` with `publishedAsOf` reprices with the releases published by that day (ING-19), labeled as such and never as the contractor's rates.
- **Output.** A report with counts by kind and status, totals and the most money to check first ([ADR 0069](0069-reconciliation-totals.md)), the same downloads as a job and pages over the Representational State Transfer (REST) application programming interface (API); never over the Model Context Protocol (MCP) server (BULK-09). Its rows are deleted with the job, or at once with **Delete reconciliation**.

### Consequences

- Good: like with like: the payment comparison no longer depends on the deductible scenario, and every recalculated amount has its steps.
- Good: nothing beyond the job's own claims can be matched, and the remittance's identifiers are never kept.
- Bad: an 837 line that Medicare split, bundled or renumbered, or a remittance that omits the allowed amount, can only be listed for review.
- Bad: claim status codes other than `22`, a payment taken back, and remark codes are shown without meanings until a permitted source gives them ([open item 83](../open-items.md#decisions)).
- Bad: a second upload type reaches the API, with its own parser surface ([threat model](../security/threat-model.md)).

## Related

- [Decision 0009: What is kept from uploads](0009-upload-privacy.md)
- [Decision 0010: In-house EDI reader](0010-edi-parser.md)
- [Decision 0069: Reconciliation totals](0069-reconciliation-totals.md)
- [Bulk pricing and EDI](../bulk-and-edi.md#payment-reconciliation)
- [REST API](../api.md#payment-reconciliation)
