# 0091: Rows pasted or imported into the worksheet count as typed

- **Status:** Accepted
- **Date:** 2027-01-02
- **Affected scope:** WS-05, WS-07, RES-03, BULK-08; F1

## Context and problem statement

**Paste rows** and **Import CSV** on the worksheet marked every line they added as uploaded. _Ask about this price_ then offered only general questions, web lookup was not offered, and a refresh lost the claim. The same lines typed by hand had none of these limits.

Both read the text in the browser. They keep only the code, modifiers, units, date of service, ZIP code and charge, each checked by the rule of its field, and drop every other column before anything is sent. What is added is therefore exactly what a person could type.

## Considered options

1. **Keep the mark**, since copied rows may come from real claims. So may typed ones.
2. **Rows pasted or imported into the worksheet count as typed.**
3. **Drop the mark everywhere**, also for a claim opened from a bulk job.

## Decision outcome

Option 2, chosen by the maintainer.

- Added rows carry no upload mark: questions, web lookup and the tab's saved draft work as for typed lines.
- A claim opened from a job keeps its marks. It comes from a file that Breaking B received, and the promise about that file, that nothing from it goes to artificial intelligence (AI) except a code with its description, still holds ([decision 0009](0009-upload-privacy.md)).
- A pasted row without a date takes the worksheet's. Where that date came from such a claim, it stays marked.

### Consequences

- Good: the same claim behaves the same however it was entered.
- Good: a refresh no longer loses pasted lines.
- Bad: an estimate of pasted lines can be sent to the AI model when someone asks about it, as a typed one can. Neither holds a field for a patient, provider or claim identifier, but a question is sent as typed, so the documentation asks people to leave patient details out of it.

## Related

- [Decision 0009: what is kept from uploads](0009-upload-privacy.md)
- [Decision 0023: worksheet state](0023-worksheet-state.md)
- [AI features](../ai-features.md#ask-about-this-price)
- [Pricing explanations](../pricing-explanations.md#paste-rows-and-import-csv)
