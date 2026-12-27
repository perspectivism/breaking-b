# 0070: A payment is checked with every claim file it answers, in one job

- **Status:** Accepted
- **Date:** 2026-12-25
- **Affected scope:** RCN-01, BULK-01, EDI-06, EDI-07, DSN-09

## Context and problem statement

Payment reconciliation was reached from a bulk job: price an 837 file, then attach the 835 on the job's page. That is not how the files come. A remittance usually arrives after the job has been deleted (24 hours by default, [ADR 0009](0009-upload-privacy.md#other-handling)), and one 835 often answers claims sent in several 837 files, while a job took one: the claims of the others were listed as unmatched. Nothing on the **Bulk jobs** page said that payments could be checked, or when.

## Considered options

1. **A choice of its own on the Bulk jobs page, which makes one job of all the claim files and attaches the payment.**
2. **A job for each claim file, with the same 835 attached to each.** Every report lists the claims of the other files as unmatched, and no total covers the payment.
3. **Keep jobs until the payment arrives.** It would hold claims, treated as protected health information (PHI), for weeks to save adding a file again.
4. **An 835 viewer without the claims.** An 835 does not give what an estimate needs, such as where the service was furnished.

## Decision outcome

Option 1, approved by the maintainer.

- **The page** offers two things by what they are for: **Estimate what Medicare should pay**, with one claim file, and **Check what Medicare paid**, with the claims sent (837) and what Medicare paid (835). Files go to the part their content says, wherever they are dropped or chosen; one that is neither, or is there twice, is named.
- **Several claim files are one upload**, one interchange after another in the body of `POST /api/v1/jobs`. Each keeps its own envelope checks and delimiters, and nothing said in one holds for the next. Claims are numbered through all of them; from the second file on, a position and a refusal name the file ("file 2, claim 3"). Since one file can hold several interchanges, the size of each file goes with the upload (`fileSize`). One unusable file refuses the upload, so no report leaves claims out unnoticed. The limits of an upload hold for all of them together. Professional (837P) and institutional (837I) claims do not share a job, whose review and prices differ.
- **Priced at once** when no claim is flagged. Otherwise the job waits in review, where the button says **Price all and compare**. An 837I job always waits, for its hospitals' CCNs to be confirmed.
- **One question for the job** (added 2026-12-27, approved by the maintainer): whether the clinicians are qualifying Alternative Payment Model participants (ADJ-10). Neither file says it, and without it every physician fee schedule line from 2026 whose two rates give two results needs review, also one paid to the cent. It is not asked per clinician, since no clinician's identifier is kept ([ADR 0009](0009-upload-privacy.md)). An upload over the REST API takes it as `qpStatus`. It can be answered or changed on the job's page too, once a payment is attached, since the result is often what raises the question (approved by the maintainer): the job is then priced again with the data it was priced with, and its payments are compared again. The job's page asks only when a line's amount depends on the answer (asked for by the maintainer): pricing records that with the job, so a job of equipment, drugs or hospital services alone does not ask. The payment check asks before it has read a file, so there the question is always shown, as optional.
- **After a refusal** the files stay on the page. The claim files keep their idempotency key, so replacing a payment file does not add the claims again; changing the claim files, leaving the page or closing its tab, deletes the job made from them.
- **The job's page** is titled **Payment check** and shows the comparison before the estimates. That is settled when the page opens, so attaching or deleting an 835 moves nothing above the report, the button included.
- **Attach 835** on a job's page stays, for a payment that is already there, and says when the job is deleted and what to do if the payment comes later.

### Consequences

- Good: the page follows the biller's work, and one 835 gives one report.
- Good: claims are kept no longer than before.
- Bad: the claim files are added again when the payment arrives.
- Bad: a payment covering both professional and institutional claims needs a check of each kind.

## Related

- [Decision 0009: What is kept from uploads](0009-upload-privacy.md)
- [Decision 0042: Payment reconciliation](0042-payment-reconciliation.md)
- [Decision 0069: Reconciliation totals](0069-reconciliation-totals.md)
- [Bulk pricing and EDI](../bulk-and-edi.md#payment-reconciliation)
