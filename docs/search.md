# Search

One box finds a Healthcare Common Procedure Coding System (HCPCS) code by its code, words from its descriptions or, when artificial intelligence (AI) is on, what you mean. You never choose a fee schedule first.

## Searching

![The Price a claim screen with "synthetic" typed in the search box and three ranked codes below it, each with its description, and the panel with the Price claim button beside them.](screenshots/search.png)

- Results update as you type: the exact code first, then codes that start with what you typed, descriptions that start with your words, descriptions that have them anywhere, and near spellings, only the closest when anything else matched. Each group is in code order, so related codes stand together. The list holds the 20 best matches and says when there are more: add a word to narrow it.
- When an Admin has turned AI on and the descriptions are indexed, a search with a word of three or more letters also finds descriptions close in meaning, such as _stick_ for a cane, listed last, the closest first. Results found both ways are the likeliest to be among the 20. A code or part of one is searched as text only, and so is any search when AI is unavailable.
- Search covers only the codes this instance has loaded from the Centers for Medicare & Medicaid Services (CMS), in effect on the worksheet's first date of service, and the codes of a Current Procedural Terminology (CPT) file an Admin uploaded ([data licensing](data-licensing.md#cpt-content)), where CPT content is shown. A code that is not loaded is not found.
- An uploaded CPT code that no CMS fee schedule loaded for that date lists says **Not priced by Medicare**. It can still be added as a line, which is never estimated. Where a fee schedule that lists CPT codes is not loaded for the date, or was loaded without its CPT rows, nothing is marked, since Breaking B cannot tell.
- When no code set is loaded for that date but CMS lists one your account may load, a row after the results offers **Load data for `<date>`**. Choosing it loads the code set with the same checks as scheduled loading, and the worksheet says when it is ready ([loading on demand](data-pipeline.md#loading-on-demand)).
- When an Admin has turned web lookup on, the last row, after **Load data**, offers **Search with Foundry · Paid lookup**. It opens your words for editing, then a preview headed **Will be sent to Foundry** that lists exactly what is sent; nothing is sent until you approve. The local matches stay listed, and up to five codes found on the web follow them, each with its source and whether Breaking B confirmed it on the page; **Add** puts one in the worksheet, where it is priced only if Medicare data for the date has it ([web lookup](ai-features.md#web-lookup)).
- Up and Down move through the results, Enter adds the code as a line, and Escape closes the list. <kbd>/</kbd> moves to the box from anywhere.
- With no result, enter the code in a line instead: the worksheet checks it when you price.

## Descriptions

- Each code shows one description: the most complete, the long one, unless you chose to show short ones first under **Advanced pricing**. The choice is saved in this browser.
- When your words matched another description, the result shows it on a second line, for example _matched: "folding walker with wheels"_.
- In a line, **Other descriptions** opens each distinct description of the code once, with its source and type: CMS; ADA for a dental code's description, searched while an Admin confirms the American Dental Association (ADA) license ([dental content](data-licensing.md#dental-content)); or AMA for a description from an uploaded CPT file, with its edition year and file name. **About this code** says the same of the description shown. A CPT code shows the uploaded file's descriptions when the file has the code, and CMS's otherwise; both are searched ([ADR 0068](adr/0068-cms-cpt-descriptions.md)). Codes and descriptions are those of the line's date of service, or today before it has one: of several years' uploaded files, only the edition for that date is searched and shown, so no code appears twice. Descriptions that differ only in case, spacing or punctuation, or a short one that only cuts a long one off, count as one. Text longer than three lines is cut, with **Show more**.
- When AI features are on, **Explain in plain language** beside a line's description shows an explanation labeled **AI explanation**, with the description it explains and that description's source. It never replaces the description ([AI features](ai-features.md#plain-language-explanations)).
- The Representational State Transfer (REST) application programming interface (API) and the Model Context Protocol (MCP) server return the same list in `descriptions`, with `matchedDescription`, say how each code matched in `matched` (`meaning` for a match by meaning), and mark a code Medicare does not price with `notPricedByMedicare`: see [REST API](api.md#requests).

## By meaning

Meaning search compares your words with an embedding, a list of numbers a Microsoft Foundry model computes for each description. CPT descriptions, uploaded or CMS's, take part while an Admin has accepted the CPT license and allowed AI use of CPT content for Foundry, and dental ones while the ADA license is confirmed; until then they are searched by their words only. Your search text goes to Foundry; nothing else about you or your worksheet does, and text shaped like a CPT code stays local unless the Admin recorded that AI may receive CPT content.

- `BreakingB.Worker ai embed` indexes each description in use, short and long, and the CMS manual passages without CPT content, and is safe to run again: it sends only what is missing ([commands](data-pipeline.md#commands)). It indexes CPT and dental content only while the permissions above hold. When one ends, search stops using that content at once, and the next run deletes its embeddings.
- A changed embedding model, or a new version of it, gets a new index built beside the old one. Searches keep using the old index, and the model that built it, until the new one is complete; the old one is kept 7 days, and `ai embed rollback` puts it back.
- A result counts only when it is close enough: a cosine distance of at most 0.6, a proposed value the AI evaluations will set.

## Related

- [Pricing explanations](pricing-explanations.md#the-worksheet)
- [REST API](api.md)
- [AI design](specification/ai.md#model-roles)
- [Known limitations](known-limitations.md)
