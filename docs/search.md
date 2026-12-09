# Search

One box finds a Healthcare Common Procedure Coding System (HCPCS) code by its code or words from its descriptions. You never choose a fee schedule first. Abbreviations and everyday words that no description uses are not matched yet ([known limitations](known-limitations.md)).

## Searching

![The search box with "synthetic" typed and three ranked codes below it, each with its description.](screenshots/search.png)

- Results update as you type, ranked: the exact code first, then codes that start with what you typed, then descriptions with your words, then near spellings.
- Search covers only the codes this instance has loaded from the Centers for Medicare & Medicaid Services (CMS), in effect on the worksheet's first date of service. A code that is not loaded is not found.
- When no code set is loaded for that date but CMS lists one your account may load, the last row is **Load data for `<date>`**. Choosing it loads the code set with the same checks as scheduled loading, and the worksheet says when it is ready ([loading on demand](data-pipeline.md#loading-on-demand)).
- Up and Down move through the results, Enter adds the code as a line, and Escape closes the list. <kbd>/</kbd> moves to the box from anywhere.
- With no result, enter the code in a line instead: the worksheet checks it when you price.

## Descriptions

- Each code shows one description: the most complete, the long one, unless you chose to show short ones first under **Advanced pricing**. The choice is saved in this browser.
- When your words matched another description, the result shows it on a second line, for example _matched: "folding walker with wheels"_.
- In a line, **Other descriptions** opens each distinct description of the code once, with its source and type. Descriptions that differ only in case, spacing or punctuation, or a short one that only cuts a long one off, count as one. Text longer than three lines is cut, with **Show more**.
- The Representational State Transfer (REST) application programming interface (API) and the Model Context Protocol (MCP) server return the same list in `descriptions`, with `matchedDescription`: see [REST API](api.md#requests).

## Related

- [Pricing explanations](pricing-explanations.md#the-worksheet)
- [REST API](api.md)
- [Known limitations](known-limitations.md)
