# 0027: Where an 837P line is priced

- **Status:** Accepted
- **Date:** 2026-12-10
- **Affected scope:** EDI-01, EDI-04, EDI-12, BULK-05; B9

## Context and problem statement

This record supersedes the "Which ZIP code" decision in architecture decision record (ADR) [0009](0009-upload-privacy.md#which-zip-code), which left two questions to B9: where an 837 professional claim (837P) gives the patient's residence and the ambulance pickup point, and which fallback applies when the service facility's ZIP code is absent (EDI-12). Electronic data interchange (EDI) rules may come only from permitted public sources (EDI-04).

B9 read the sources listed in [Bulk pricing and EDI](../bulk-and-edi.md#sources-and-field-rules). They show that the subscriber is always the patient for Medicare (S1), that the durable medical equipment contractors route claims by the subscriber's state (S2), that equipment is priced in the state of the patient's permanent residence (S6), and that a service facility address is sent only when the service was performed somewhere other than the billing provider's address, and always for services in the patient's home (S7). The current manual (S8) instead requires the address for the version 5010 claim regardless of where the service was performed, as the implementation guide directs; Medicare claims still carry the billing provider's address, so S7's rule decides when that address is the place of service. They do not say how to tell the service facility's address apart from the claim's other addresses, nor where the ambulance pickup point is (S5).

## Considered options

1. **The billing provider's ZIP code when the claim has no other address; flag otherwise.** Uses only what the sources establish.
2. **Read the service facility address by its loop's entity code.** The code is defined only in the implementation guide, which EDI-04 forbids.
3. **Always the billing provider's ZIP code.** Wrong whenever the service was performed elsewhere.

## Decision outcome

**Option 1.**

| Payment system | Priced by | From an 837P |
| --- | --- | --- |
| Drugs, laboratory | None | Not read |
| Physician, anesthesia, contractor schedule, surgical center, and others priced where the service was performed | Where the service was performed | The billing provider's ZIP code, when the claim holds no other address and the line's place of service is absent or the same as the claim's and is not the patient's home; otherwise flagged |
| Equipment | The patient's permanent residence | The patient's state, from the subscriber's address; never a ZIP code from the file. Flagged without it, or for the patient's ZIP code where the state has a rural amount or a former bidding area for the item |
| Ambulance | The pickup point | Flagged: no permitted source read places it |
| Hospital outpatient | The hospital | Its identifier instead (R3) |

A ZIP code from one party is never used for another: the billing provider's never prices equipment or ambulance, and a billing provider without an address never takes the previous one's. Which place of service wins when the claim's and a line's differ is in no source read, so such a line is flagged rather than guessed. A line not priced by location keeps no ZIP code, and a line whose payment system is not known yet (flagged while read, with a code or modifier waiting for review, a Level I line while Current Procedural Terminology (CPT) content is off, or not checked) takes none from the file and keeps the patient's state. A flagged line is priced once the user enters the missing value in review. ADR 0009's list of kept fields is unchanged; the patient's state is kept as the line's state.

### Consequences

- Good: every ZIP code that prices a line has a cited source, and none is guessed.
- Bad: claims with a separate service facility address, and all ambulance lines, need a ZIP code entered in review until a permitted source settles them ([open items](../open-items.md#decisions)).

### Status of ADR 0009

This record replaces only ADR 0009's "Which ZIP code" decision; its other decisions stay in force, so ADR 0009 shows "Accepted; partly superseded by ADR 0027".

## Related

- [ADR 0009: What is kept from uploads](0009-upload-privacy.md)
- [Bulk pricing and EDI](../bulk-and-edi.md#which-zip-code-prices-a-line)
