# 0009: What is kept from uploads

- **Status:** Accepted; partly superseded by [ADR 0027](0027-claim-locations.md)
- **Date:** 2026-12-08
- **Affected scope:** BULK-01, BULK-05, BULK-08, EDI-14, RCN-04, API-03, OBS-07, SEC-04; B7, B9, C3, E2, G1

## Context and problem statement

Uploaded claims contain protected health information (PHI). Jobs must survive a worker crash, so something must be stored. BULK-05 asks for the approved list of fields.

## Considered options

1. Keep only listed pricing inputs, for a short time
2. Keep the raw file, encrypted: retries are simpler, but every name and diagnosis is held
3. Keep nothing: a crash or a second download means another upload

## Decision outcome

Option 1. The raw file is read as a stream in `api` memory and never written. Of its contents, only these fields are stored (with any original value the user edits, and the results priced from them), in the `job` schema (encrypted at rest on Azure; with Docker Compose, only if the computer's disk is encrypted), until **Delete job** or the end of retention (24 hours by default):

| Field | From | Why |
| --- | --- | --- |
| Claim and line position | All | Names a row in results |
| Claim control number | 837, or a CSV's own line identifier | Matches results to claims; **treated as PHI** |
| Claim control number of a skipped claim, cut to 38 characters as a priced claim's is | 837 only (added 2026-12-21, approved by the maintainer) | Matches remittances only (RCN-02): a remittance claim that answers a skipped claim says so, and a number shared with one is never matched as certain. Not listed with the skipped claims, in their CSV or in the API; **treated as PHI** |
| Code, modifiers in order, units or minutes | All | Pricing |
| National drug code quantity and unit | 837, only where a cited rule uses it | Pricing |
| Dates of service | All | Pricing |
| Place of service or setting | All | Pricing |
| The ZIP code that prices the line, up to nine digits, or a state where that alone prices it | All ([ADR 0027](0027-claim-locations.md) for 837P) | Payment locality. For equipment it is the patient's own |
| For each 837 claim: the patient's state and ZIP code, the ZIP code where its services were performed (the service facility's or the billing provider's), and, for an 837P, the ambulance pickup ZIP code; for an 837P line, its own service facility and pickup ZIP codes | 837P ([ADR 0027](0027-claim-locations.md)), 837I ([ADR 0039](0039-opps-pricing.md)) | Locating a line again when review corrects its code or date |
| Charge | All | Charge review |
| Provider type, from the provider taxonomy, which is not kept; or that the taxonomy gave none (added 2027-01-01) | 837P | Pricing; a payment check says why a line may be another clinician's |
| Whether another insurer pays before Medicare (added 2027-01-01) | 837 | The estimate's label |
| Whether a skipped claim is another insurer's (added 2027-01-02) | 837 | Counted apart from the claims to correct |
| For each 837I line: the setting, and the hospital's CMS Certification Number (CCN) found for the billing provider's National Provider Identifier (NPI), which the user can change | 837I ([ADR 0039](0039-opps-pricing.md)) | Wage index; identifies an organization. The type of bill and revenue code are checked and not kept; the NPI is not kept |
| Pricing choices the user adds (such as rental month, patients, participation, qualifying status, deductible, session) | Review ([ADR 0028](0028-job-review.md)) | Pricing |
| Patient, provider and provider group numbers within the job | Calculated | [Linking claims](#linking-claims) |

From an 835 remittance advice attached to a job ([ADR 0042](0042-payment-reconciliation.md)), with the field rules in [Bulk pricing and EDI](../bulk-and-edi.md#835-field-rules):

| Field | Why |
| --- | --- |
| The remittance claim's patient control number | Matches it to the job's claim; **treated as PHI** |
| The claim's status code, charge, payment, patient responsibility, adjustments and remark codes, as reported | Shown in the report (charge, payment and patient responsibility in the REST API rows and JSON downloads) |
| For each line: the code qualifier, code and modifiers paid, and those submitted when Medicare changed them; charge; payment; units paid and submitted; dates of service; allowed amount; adjustments and remark codes | Matching and comparison |
| The day the claim was paid | Orders a payment, the reversal that took it back and the one that replaced it |
| For each transaction: the total payment, and each provider-level adjustment's fiscal period date, reason code and amount | Shown apart from the claims |
| A keyed digest of the file | Keeping one copy of the same bytes |
| The claim filing indicator | A claim another payer paid is not compared (added 2027-01-01) |
| Why a remittance claim could not be read, with its position and its patient control number where that could be read (added 2027-01-01) | Listed in the report, and said on the claim it answers; the number is **treated as PHI** |

CSV is comma-separated values. Never stored: names, birth dates, member numbers, street addresses, diagnoses, individual provider identifiers, the payer's claim control number, check and trace numbers, the provider and reference of a provider-level adjustment, or any field not listed.

### Which ZIP code

Superseded by [ADR 0027](0027-claim-locations.md), which settles the 837 sources this section left open and also keeps a claim's other ZIP codes, so a line corrected in review can be located again. The original decision, kept for the record: a claim can hold several ZIP codes; only the one Medicare prices by is used, and no other is kept:

| Payment system | Priced by | In an 837 |
| --- | --- | --- |
| Drugs, laboratory | None | Not read |
| Physician, anesthesia, contractor schedule, surgical center | Where the service was given | Service facility ZIP code, with the fallback EDI-12 defines |
| Equipment | The patient's permanent residence | **No permitted source read yet** |
| Ambulance | The pickup point | **No permitted source read yet** |
| Hospital outpatient | The hospital | Its identifier instead |

The service facility ZIP code is **never** substituted for a residence or pickup point, which would give wrong prices. Until B9 finds a permitted source (EDI-04), 837 equipment and ambulance lines are flagged as missing a location, which the user can enter in review. A CSV's ZIP column already means the ZIP code that prices the line.

### Linking claims

Some rules span claims for one patient (EDI-14), but workers price later, from stored inputs. While reading the file, `api` matches patients and providers in memory, then stores only numbers that count from 1 within the job: one for the patient, one for the provider or supplier, and one for its group where a rule needs it. Each rule compares the numbers and the stored dates its [scope](../specification/pricing-engine.md#scope-of-cross-line-rules) names, so editing a date in review stays correct. An uncertain match gets no number, is linked to nothing and is reported. The numbers say which claims belong together, not whose they are. As built in C3: the patient is matched by Medicare Beneficiary Identifier and birth date, and the provider by the billing provider's National Provider Identifier, since no permitted source read gives the rendering provider's; an identifier seen with two birth dates is uncertain. No rule needs a group number yet, so none is kept ([claims linked in a file](../bulk-and-edi.md#claims-linked-in-a-file)).

### Other handling

**Repeat uploads (API-03).** To tell a retry from different inputs, the job keeps a keyed digest of the upload; its key is random, per job, and deleted with it.

**End of retention and Delete job.** BULK-01 names an `expired` state. Instead, a job past retention is deleted, inputs and results together, so no state remains to show: from that moment its URLs answer 404, as for a job the caller does not own, and cleanup removes its rows within minutes. **Delete job** ends the job's retention at once and wakes the cleanup (changed 2027-01-02, approved by the maintainer; before, the request itself removed the rows, and failed for a large job). A worker pricing the job loses it at its next write. The cleanup removes a job's rows a part at a time, the job itself last, so no transaction is long.

**Elsewhere:** nothing from an upload reaches logs, telemetry, artificial intelligence, web lookup, notices or URLs. `Bulk` cannot reference `Ai`. Retries use stored inputs. Rows pasted or imported into the worksheet are not uploads and count as typed ([ADR 0091](0091-pasted-rows-count-as-typed.md)).

**Explain in plain language (changed 2027-01-02, decided by the maintainer).** One exception, started by the user for one line at a time: **Explain in plain language** may send a line's HCPCS code, as it stands in the loaded code set, with that code set's description, to the model and, where that description is a clipped one and web lookup is on, to web search. Nothing else of the line, the claim or the result goes with it: no patient, provider or claim identifier, date, modifier, units, place, charge or amount, and no other line. A code that is not in the loaded code set sends nothing. The button stays on every line because official descriptions are often too technical, uploaded lines included.

**Backups** can hold job rows until they expire ([operations](../specification/operations.md#backup-and-restore)); the restore runbook deletes all jobs.

### Consequences

- Good: a leak of the job table exposes codes, dates and ZIP codes, not names.
- Bad: since 2026-12-10, an 837P job keeps up to three ZIP codes and the patient's state for each claim, not only the one that prices each line, so a line corrected in review can be located again ([ADR 0027](0027-claim-locations.md)). They are protected like every other kept field above.
- Bad: dates, ZIP codes and control numbers can still identify someone, so the data is handled as PHI.
- Bad: a wrong parse cannot be re-read; the user uploads again.
- Breaking B makes no claim of compliance with the Health Insurance Portability and Accountability Act.

## Related

- [Decision 0042: Payment reconciliation](0042-payment-reconciliation.md)
- [Threat model](../security/threat-model.md)
- [Database](../specification/database.md#operations-and-jobs)
