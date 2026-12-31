# 0082: Explanations read web pages where the description is clipped

- **Status:** Accepted
- **Date:** 2026-12-30
- **Affected scope:** AI-14, AI-04, AI-07, AI-01

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

The Centers for Medicare & Medicaid Services (CMS) publishes only a clipped short description of most Current Procedural Terminology (CPT) codes. The full one is in the American Medical Association's (AMA) data file, which an Admin may upload. [ADR 0081](0081-explanations-that-say-what-is-done.md) let the model add general medical knowledge to what the clipped words say. With a real model, an explanation still said that a service treats a joint, when it treats the nerves that supply the joint. The clipped words name only the joint, and a warning in the instructions did not make the model certain of the rest.

## Considered options

1. **Better instructions only.** The model still has nothing to check its reading against.
2. **No explanation without a full description.** It takes the button away from the codes that need it most.
3. **Read web pages about the code first**, while web lookup is on.
4. **Read them only after a preview and approval**, as for a missing description. The preview would show a code and a description the person is looking at.

## Decision outcome

Options 1 and 3.

- **When.** The description in use is a short one, web lookup is on and may be used, and the code has no explanation written with a web page. A full description, such as one from the AMA's file, is never searched for.
- **What is sent.** The code and its loaded description, under the same permission for CPT content as any lookup. Dental codes are never sent: the license an Admin confirms for them does not name web search.
- **Which pages.** At most three that name the code, from the search tool's metadata, fetched by Breaking B: those of CMS and Medicare contractors first, then any other publisher's. A page that cannot be read or does not name the code makes room for the next one found, for up to 20 seconds. Any publisher counts here, unlike for a question about Medicare, because the pages say what a service is, not what Medicare pays.
- **What the model does with them.** It gets their passages about the code as data. The checks of ADR 0081 stay: no amount, no web address, and no sentence about payment or coverage.
- **What is shown.** The words are labeled **AI explanation**, with the description and links to every page the model was given, not only those it says it used: a model can leave one out. Without a page, the words say general medical knowledge instead, and "No source page could be read, so this explanation is not verified."
- **What is kept.** The explanation, with each page's title, address and time, once per code, description and release, for every user. The pages' text is not kept. An explanation written without a page is not final: the web is searched again the next time someone asks for it with web lookup on, and it is written again once a page is found.
- **Cost.** One paid search per code, and one more each time someone asks while no page has been read. Each takes a request slot like any other lookup. Where the daily limit is reached, the explanation is written without the web and says so by its label.

### Consequences

- Good: a reader can open the pages and check the explanation.
- Good: once a page is read, the search is paid for once per code, not once per reader.
- Bad: a publisher other than CMS can be wrong, and the model can misread a page. The words stay labeled as AI's and never change a price.
- Bad: the first explanation of such a code takes longer, because pages are fetched.

## Related

- [AI features](../ai-features.md#plain-language-explanations)
- [AI specification](../specification/ai.md)
- [ADR 0068: CMS's descriptions of CPT codes](0068-cms-cpt-descriptions.md)
- [ADR 0080: what Ask about this price may look up](0080-what-the-ask-box-may-look-up.md)
- [ADR 0081: explanations say what is done](0081-explanations-that-say-what-is-done.md)
