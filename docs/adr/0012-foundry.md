# 0012: Foundry through the OpenAI .NET library

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** AI-01 to AI-16, ADM-11, SEC-02; B10, P4

## Context and problem statement

Artificial intelligence (AI) features need text generation with structured output, embeddings and, optionally, web search. AI-11 asks which library calls Microsoft Foundry.

## Considered options

1. The `OpenAI` .NET library with `Azure.Identity`, calling the Responses interface
2. `Azure.AI.Projects`, with agents stored in Foundry
3. An agent framework

## Decision outcome

Option 1. Microsoft [recommends the Responses interface](https://learn.microsoft.com/azure/foundry/openai/supported-languages) for new applications and documents this library for it, with [web search as a tool](https://learn.microsoft.com/azure/foundry/openai/how-to/web-search) on the request (retrieved 2026-12-08). Breaking B keeps no agent or conversation in Foundry, so the rest of options 2 and 3 is unused.

- In Azure the credential is the pod's workload identity by name, never a chain that tries several.
- One gate in the `Ai` module makes every call ([what is sent](../specification/ai.md#what-is-sent)). Tests replace the transport with recorded responses.
- **Models:** the provisional defaults in [Model roles](../specification/ai.md#model-roles).
- **Web lookup:** the web search tool added directly, which uses Web IQ. Its [terms](https://www.microsoft.com/en-us/webiq/webiq-legal), read 2026-12-10, forbid storing, caching or indexing what the search returns and using it to evaluate models. Breaking B keeps only its own findings, with the address of the page each cites, never Web IQ's results; shows at most 200 characters quoted from one source; and keeps only its own findings and scores from an evaluation run ([open item 36](../open-items.md)). Web lookup stays off until an Admin enables it, after the setup screen states these terms.
- **Prompt attacks:** Prompt Shields through the deployment's [guardrail](https://learn.microsoft.com/azure/foundry/guardrails/how-to-create-guardrails) (read 2026-12-10), with document attack detection turned on by `foundry.bicep` and `ai-setup.sh`, rather than a separate call to the Content Safety `shieldPrompt` operation: no second resource, role or round trip, and the check covers exactly what the model receives. Outside text is wrapped in the guardrail's document delimiters; a block or an attack annotation is a refusal. Foundry's other content filters are kept from blocking medical wording as far as Azure allows ([Change what is blocked](../ai-features.md#change-what-is-blocked)) ([Prompt attacks](../specification/ai.md#prompt-attacks)).
- **Limits** are Breaking B's own (AI-08); Azure's cost controls are not enforcement.

Signing in to Foundry from a local instance is [ADR 0029](0029-local-foundry-sign-in.md).

### Consequences

- Good: one small dependency and stateless calls that are easy to record.
- Bad: typed support for newer tool fields may lag; those may need raw request fields.
- Bad: the library marks its Responses client as for evaluation (diagnostic `OPENAI001`), as Microsoft's Foundry samples also suppress; an update may change it.
- Bad: web search data may leave the Azure compliance boundary, so it is off by default and disclosed.

## Related

- [Artificial intelligence](../specification/ai.md)
