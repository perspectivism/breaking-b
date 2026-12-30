# 0081: Plain-language explanations say what is done

- **Status:** Accepted
- **Date:** 2026-12-30
- **Affected scope:** AI-14, EXP-09

## Context and problem statement

**Explain in plain language** let the model reword a description and add nothing. The Centers for Medicare & Medicaid Services (CMS) publishes only a clipped short description for many codes, so with a real model the explanation spelled out the abbreviations and told a biller nothing new. One was also misleading: it named the joint, although the service treats the nerves of the joint.

## Considered options

1. **Reword only.** Safe, and of little use where the description is short.
2. **Remove the button** for codes with only a short description, which are the ones that need explaining most.
3. **Let the model use general medical knowledge** for what is done and why, and keep it away from everything that decides an amount.

## Decision outcome

Option 3.

- The model gets the code and the description shown, and says what is done or supplied, to which part of the body, and what it is usually for.
- It says what one unit stands for only when the description itself does ("each", "additional", minutes), because a guess could put wrong units on a claim.
- It says nothing about prices, payment, coverage, modifiers or billing. Breaking B leaves out a sentence about payment or coverage, and refuses a reply with an amount or a web address.
- It names a word it cannot make out instead of guessing, and does not recite an official description from memory.
- The page says the words were written by AI from the named publisher's description and general medical knowledge. The file and row moved under **About this code**.

The medical wording is not checked against a source, which the label says. It never becomes a description, is not searched and changes no estimate.

## Related

- [ADR 0082: explanations read web pages where the description is clipped](0082-explanations-read-the-web.md)
- [AI features](../ai-features.md#plain-language-explanations)
- [Spec 2 AI-14](../../specs/02-application/spec.md#14-ai-with-microsoft-foundry)
- [ADR 0068: CMS's descriptions of CPT codes](0068-cms-cpt-descriptions.md)
