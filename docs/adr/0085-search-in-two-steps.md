# 0085: The search box lists matches by words at once, then close matches

- **Status:** Accepted
- **Date:** 2026-12-31
- **Affected scope:** SRCH-02, SRCH-03, SRCH-05, AI-02

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

With artificial intelligence (AI) on, a search asks Microsoft Foundry what the words mean. That can take seconds, and the box listed nothing until it was done, although the codes that have the words were found at once. The list also said nowhere why it held a code without those words.

## Considered options

1. **Only show that it waits.** The user still waits for codes that are already known.
2. **Fill the list as answers come, best first.** Codes would move under the pointer.
3. **Two steps: what has the words, then the rest under it.**
4. **A heading for every kind of match.** Medicare's groups have headings already, so a short list would be mostly headings.

## Decision outcome

Option 3, with one new heading, **Close matches**, over the codes found only by meaning or near spelling.

- **First step.** Up to 15 codes that have the words, in reading order, and whether more is to come. Near spellings wait for the second step, unless one word was typed and nothing has it.
- **Second step.** The same codes in the same places; then more that have the words, up to 20 in all; then the close matches, closest first, near spellings last. At least three places are kept for codes found by meaning alone, when there are any, so a common word does not take them all.
- **While typing goes on** (2026-12-31). The list for the last letters stands until the next answer, so it does not empty and fill at each one. After 0.4 seconds without an answer it dims, and after 2 seconds it goes. The second step is asked for 0.3 seconds after the first is answered, and not at all when typing goes on.
- **When there is one step.** AI is off or cannot answer, the search is a code or an everyday name that found its group, or its meaning is remembered.
- **Everyone else.** `POST /api/v1/codes/search` without `step`, and the `search_codes` tool, give the 20 best in one answer, as before.

### Consequences

- Good: codes that have the words never wait for Foundry, and it is plain which ones do not have them.
- Good: a word is not sent to Foundry a letter at a time.
- Bad: close matches come at least 0.3 seconds after the codes that have the words.
- Bad: the app sends two requests for such a search, and the text search runs twice.
- Bad: the first 15 are chosen by words alone. A code that both kinds of match would have ranked higher can come after them.

## Related

- [Search](../search.md)
- [ADR 0073: Medicare's service groups](0073-medicare-service-groups.md)
- [ADR 0079: search by meaning prepares itself](0079-search-by-meaning-prepares-itself.md)
