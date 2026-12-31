# 0080: What Ask about this price may look up

- **Status:** Accepted
- **Date:** 2026-12-30
- **Affected scope:** AI-01, AI-04, AI-07, RES-03, BULK-08

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

**Ask about this price** knew only the calculation steps and the loaded documents of the Centers for Medicare & Medicaid Services (CMS). With a real model, three kinds of question failed:

- "What's the code for lumbar?", asked about a cervical procedure, found nothing: the model saw no descriptions and could not search codes.
- Two of the five general questions Breaking B itself offers were answered "I couldn't find a CMS source for this", because the answers depended on which passages a search happened to return.
- A question the loaded documents do not cover ended there, although web lookup was on.

## Considered options

For general questions:

1. **Tune the search and the instructions.** The answers would still vary, cost a model call and fail when AI is unavailable.
2. **Write the answers.** The five questions are fixed, and so are the CMS pages that answer them.

For a question nothing local answers:

1. **Offer a web lookup with the usual preview.** The preview would repeat the words just typed.
2. **Search at once, sending only the question.** Pressing **Ask** is the choice, and the box says beforehand what may be sent and that it is paid.

## Decision outcome

Option 2 for both.

- **General questions** have written answers in `data/ai/general-answers.json`. Every sentence about Medicare's rules names the CMS or Medicare.gov page that states it, with the date it was read. No model is called, so an upload screen sends nothing at all. The model gets the same sentences as sources for typed questions.
- **Every line.** A question is about the whole claim, so nothing asks which line it is about: every line goes with it, with its code, description and amounts. The calculation steps of all of them go too, up to a limit. On a larger claim they go for the lines the question names, by number, code or words, then for as many others as fit; the rest go with their amounts.
- **The claim's codes and descriptions** are sent with a typed question, under the same rules for Current Procedural Terminology (CPT) content as before.
- **Codes.** Whether a question asks for a code is settled in a small call of its own, which gives only words to search for. Left to ask for a search while answering, a real model answered from the claim instead. Breaking B's own search runs for the date of service of the claim's first line, the model picks from what it finds, and the codes are listed whatever the answer says. A sentence naming a code that was not sent is dropped. Codes appear as a list with their loaded descriptions, and **Add to claim** puts one on a new line.
- **The web** is searched only when web lookup is on, nothing Breaking B holds supports an answer, no code was found and the question is about Medicare. Only the question is sent, since [decision 0083](0083-questions-answered-from-amounts-and-rules.md) with the service it is about named. Candidate pages come from the search tool's metadata, Breaking B fetches at most three itself, and only pages of CMS, Medicare.gov and Medicare contractors count. Their text answers this one question and is not kept. A search takes a request slot like any other lookup.
- **Find a code with AI**, from search, works the same way: loaded codes first, the web only when none is for the words. Searching the web alone found nothing for "cervical rfa", because pages write the procedure out.
- **Last year.** A question about last year prices every line a year earlier before the model is asked, so both results are there to compare. The suggested question no longer uses a model ([decision 0083](0083-questions-answered-from-amounts-and-rules.md)).
- **Lookups of a missing code, description or rate** keep their preview and approval: they send fields taken from the claim, not words the person just typed.

### Consequences

- Good: the general questions are answered at once, at no cost, the same way every time, also when AI is unavailable.
- Good: every code comes from loaded data, and every web source is a page Breaking B fetched.
- Bad: the written answers need rereading when CMS changes a rule they state; each source's date shows how old it is.
- Bad: a typed question takes two model calls or more instead of one.
- Bad: a person can type patient details into a question. This cannot be detected, so the box says to leave them out.

## Related

- [Ask about this price](../ai-features.md#ask-about-this-price)
- [AI specification: asking about a price](../specification/ai.md#asking-about-a-price)
- [Decision 0012: Foundry](0012-foundry.md)
- [Decision 0045: one-click data and grounded gaps](0045-one-click-data-and-grounded-gaps.md)
- [Decision 0051: web finding terms](0051-web-finding-terms.md)
- [Decision 0083: questions answered from amounts and rules](0083-questions-answered-from-amounts-and-rules.md)
