# 0088: Medicare's coverage policy pages are read under the licenses accepted at setup

- **Status:** Accepted
- **Date:** 2027-01-01
- **Affected scope:** AI-01, AI-04, CPT-10, CPT-11, ING-20; adds to [ADR 0083](0083-questions-answered-from-amounts-and-rules.md)

## Context and problem statement

"How often is this covered?" is a common billing question. For many services the only place that answers it is the Medicare Coverage Database of the Centers for Medicare & Medicaid Services (CMS): national coverage determinations (NCDs), and the local coverage determinations (LCDs) and billing articles of Medicare's contractors. Web lookup finds these pages, and a question's answer could already cite one. Spec 2 asks for a decision first, because CMS has readers of that database accept the license agreements of the American Medical Association (AMA), the American Dental Association (ADA) and the National Uniform Billing Committee (NUBC).

What three of its pages hold, an LCD, an article and an NCD read 2027-01-01:

- the policy's text, in the page as CMS serves it;
- on the LCD and the article, license agreements for the AMA's Current Procedural Terminology (CPT), the ADA's dental codes and the NUBC's manual, after the policy's text; the NCD has none;
- on the LCD, a section "Summary of Evidence" after the limits, which reports what societies recommend.

## Considered options

1. Leave these pages out. Questions about coverage then mostly end in "I couldn't find a CMS source for this."
2. Read them whenever web lookup is on.
3. **Read them only while the AMA's and the ADA's licenses are accepted in this instance.**

## Decision outcome

Option 3, decided by the maintainer. An Admin accepts both licenses on the setup screen, before any question can be asked, and can withdraw either one later.

- **The check.** Before each search, Breaking B reads whether both acceptances hold. If either does not, no page under `cms.gov/medicare-coverage-database/` is fetched, for a question, an explanation or a web lookup, and one that another address leads to is not used.
- **The NUBC.** Breaking B has no acceptance of its agreement, and doesn't use its content: the parts of a page with bill types and revenue codes are cut before anything is searched or sent.
- **What is used.** The text before the evidence. The license agreements are cut too. A heading counts where it stands on a line of its own: the first is the page's menu, the second the section.
- **Codes on the page** follow the rules every web page does: a passage that may hold CPT content is sent to Foundry only under the AI use of CPT, and one with a dental code only while the ADA's license is accepted.
- **Nothing is kept** but the record of the fetch: address, time and checksum.
- **Not decided here:** loading the database itself, or listing the policies that may apply to a code. Its downloads have terms of their own.

### Consequences

- Good: a question about coverage is answered from the policy, with a link to it.
- Good: withdrawing a license stops the reading at the next question.
- Bad: an instance that accepted only the AMA's license gets no coverage page.
- Bad: a page CMS lays out differently may be cut in the wrong place. The link lets the reader check.

## Related

- [Ask about this price](../ai-features.md#ask-about-this-price)
- [Data and licensing](../data-licensing.md)
- [Decision 0047: the license checklist](0047-license-checklist.md)
- [Decision 0083: questions answered from amounts and rules](0083-questions-answered-from-amounts-and-rules.md)
