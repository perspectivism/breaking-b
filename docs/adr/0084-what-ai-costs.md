# 0084: The AI cost estimate uses Microsoft's prices for the models in use

- **Status:** Accepted
- **Date:** 2026-12-31
- **Affected scope:** OBS-03, AI-10, AI-11

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

The artificial intelligence (AI) dashboard estimated cost from two prices the operator typed in. They were 0 until someone did, so it showed $0 for tokens. One pair of prices also covered every model, although an instance runs up to three and the operator can change them. Each has its own price: output tokens of one can cost 20 times another's.

Microsoft's [Azure Retail Prices service](https://learn.microsoft.com/rest/api/cost-management/retail-prices/azure-retail-prices) is public and lists Foundry models by region. It names them in shorthand, such as "5.4 mini Inp Dz" for input tokens of `gpt-5.4-mini` in a data zone deployment, with separate entries for cached input, batch, priority and long prompts.

## Considered options

1. **Keep the typed-in prices.** They are wrong after a change of model or price, and nothing says so.
2. **Prices committed to the repository.** They age between versions, and cover only the models and regions someone thought of.
3. **Read the price list for the models in use.**
4. **Read the operator's actual cost from Azure.** It is exact, but needs a further Azure role, arrives hours later, and does not split by feature.

## Decision outcome

Option 3.

- **When.** `api` reads the prices once a day while AI is on, and within a minute or so for a model without one, such as a model just changed. Each price is kept with the time it was read, and stays when the list cannot be read.
- **Which.** Tokens are counted by model, so each has its own price, and tokens of a model used earlier keep that model's. The price of web searches comes from the same service.
- **Matching.** An entry counts only when every word of its name is understood and the rest is exactly the model's name. If no entry matches, or two disagree, there is no price.
- **No price is not zero.** The dashboard says **Price not found**, for the model and for the total.
- **Region and deployment type.** `ai-setup.sh` and `deploy.sh` record them (`Foundry:Region`, `Foundry:DeploymentType`), since each combination has its own price. An instance connected before this has no prices until its script runs again.
- **What is sent.** The region's name and a position in the list; no model, sign-in, usage or claim data.

### Consequences

- Good: the estimate follows the models in use and the current prices, with nothing to type in.
- Bad: it is still an estimate. It leaves out the discount for cached input, the higher rates for very long prompts, taxes and agreed discounts, and prices the whole time range at today's price. The Azure bill is the real amount.
- Neutral: [Prompt Shields](../ai-features.md#prompt-shields) has no line in the estimate (2027-01-02). Microsoft support says its cost is included in the token price; [open item 122](../open-items.md) checks that on a bill ([costs](../specification/costs.md#ai)).
- Bad: Microsoft can change its shorthand. A new model may then have no price until Breaking B learns the word, and the dashboard says so.

## Related

- [Cost estimates: AI](../specification/costs.md#ai)
- [Operations: dashboards](../specification/operations.md#dashboards)
- [ADR 0012: Foundry through the OpenAI .NET library](0012-foundry.md)
- [ADR 0030: telemetry](0030-telemetry-transport.md)
