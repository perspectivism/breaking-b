# 0051: A web finding outlasts its lookup only under recorded terms

- **Status:** Accepted
- **Date:** 2026-12-18
- **Affected scope:** AI-04, AI-16, ENG-13, ING-20, PS-11; F1

## Context and problem statement

AI-16 stores or shares a web finding only where the source's recorded terms permit it, and shows any other "for that lookup only". AI-04 and ENG-13 keep every finding as a small record on the server, because **Use this rate** reads the amount from that record and never from the request. Findings from Medicare contractors, whose terms are not recorded, were kept for 30 days: never reused or shared, but stored.

## Considered options

1. **Keep a finding without recorded terms for a short, fixed time, for its own lookup only, then delete it.**
2. **Never store it.** **Use this rate** would have to trust an amount the browser sends back, which ENG-13 forbids.
3. **Record each contractor's terms.** Several publish terms that an operator would have to accept ([decision 0050](0050-contractor-terms-before-use.md)), which Breaking B never does.

## Decision outcome

Chosen: option 1, with 24 hours, so a person can finish a worksheet in the day without paying for the lookup again.

- `terms` in `data/ai/publishers.json` records what each kind of publisher permits, with its source and the date it was read: CMS, and a hospital's own price file, which 45 CFR 180.50(d)(3) requires to be accessible without barriers, "to automated searches and direct file downloads" included. The rule does not speak of reuse; PS-11 decides to share those prices.
- A finding from any other page is marked `lookup_only`. Only its owner sees it, no later lookup reuses it, and every API instance deletes expired ones every 5 minutes.
- The other findings last as long as the Admin sets for their kind in **Settings → AI features**, from 1 to 365 days. A change applies to findings saved from then on; those saved before keep their date.

### Consequences

- Good: nothing from a site whose terms are not recorded is kept for longer than a day.
- Bad: a worksheet opened a day later asks for a new paid lookup for a contractor's rate.

## Related

- [Artificial intelligence](../specification/ai.md#web-lookup)
- [Decision 0012: Foundry](0012-foundry.md)
- [Decision 0050: contractor terms](0050-contractor-terms-before-use.md)
