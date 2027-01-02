# 0083: Questions answered from amounts and rules, not from what happens to be near

- **Status:** Accepted
- **Date:** 2026-12-31
- **Affected scope:** AI-01, AI-04, AI-07, RES-03

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

[Decision 0080](0080-what-the-ask-box-may-look-up.md) widened what **Ask about this price** can look up. Asked nine questions with a real model, it still got several wrong:

- "What does Medicare pay in total?" had no total to read, and adding is not the model's work.
- "What does the patient pay?" lacked the shares of a line that still had a question open, although the worksheet shows them for each answer.
- "How many times a year is this covered?" was answered no. The model cited what the estimate says about the code, which is true and does not answer the question. The answer looked supported, so the web was never searched.
- "What changed since last year?" was long and mixed up which amount belonged to which year.

## Considered options

1. **Instructions only.** They said all this already: do not calculate, cite what states it.
2. **A larger model.** It costs more, not every subscription has one, and a wrong answer would only be rarer.
3. **Leave nothing to work out.** Breaking B sends finished amounts and rules, checks where a rule was read, and answers what needs no model itself.

## Decision outcome

Option 3.

- **Amounts.** Each line's allowed amount, Medicare's share and the patient's go as sentences, for each answer still open and each deductible case. So do the whole claim's, once for each payee, with any line left out named. When a claim is priced again, each line's difference goes too. All are sums and differences of the engine's amounts.
- **Rules of each code.** The unit limit, whether it is an add-on code and which primary codes it goes with, and how both sides are billed go with every question, from the same files the worksheet uses.
- **Where a rule is stated.** The model says whether a question asks what Medicare covers, allows or requires, and which passages or rules state exactly that. With none named, the answer does not count, whatever else it cites; nor does it where the answer itself cites no such rule (added 2027-01-01), since a model named a source and then wrote that nothing says how often. Then the web is searched if web lookup is on, and otherwise the person reads that no source was found.
- **What changed since last year?**, the suggested question, is answered by the engine without a model: the claim, each line, and the values that changed in Medicare's files. The same question in other words goes to the model with both prices and the differences.
- **Questions about every line** (added 2026-12-31). What is wrong with the claim, what the patient owes for each line and which modifiers each line needs are answered by the engine too. A model asked about twelve lines stopped at the fourth, gave one line's modifier to another, and said Medicare pays all that the patient does not. A question that changes the claim, such as "if it were a rental", still goes to the model, which can have it priced again. So does one that holds a word these answers do not account for, or that is asked of an estimate with earlier rates, whose amounts they do not read.
- **A change is always priced** (added 2026-12-31). Asked what a claim pays without a line's modifier, a model said the line's amount stays the same; without it the line has no price. So the model also says whether the question is about a change, and one it does not name is asked for once more. Breaking B reads it from the question's words only where they suppose something and leave no doubt: one number of units or a modifier taken off, on one line, with no code that is not on the claim. A number beside a limit, or in "the price of 1 unit", is no change. Where the line or modifier stays unclear, the answer says so and gives no amount; where a change was not priced after all, it says that its amounts are for the claim as entered. A change of a claim gets the claim's new total as well.
- **What a change comes to is the engine's to say** (added 2027-01-01). Given the claim as entered and as changed, a model said that a line "still allows" its old amount, when the line has no price with the change. The old amount is the engine's too, so the check of amounts let it through. The engine's sentences now always answer.
- **Breaking B writes every amount** (added 2027-01-02). The checks above compare what a model wrote with the engine's amounts, and a review still found ways past them: a unit price told as the line's, a share told as the allowed amount. So the model no longer writes an amount of the estimate. It cites the record or step, and Breaking B puts that record's own sentence there. A model sentence that gives one anyway is replaced the same way. What a question changes is said in words, for each line it names.
- **Written answers on appeals, the Advance Beneficiary Notice and filing deadlines** (added 2027-01-02). Billers ask about them, and no estimate answers. They are written from the Medicare Claims Processing Manual, without amounts that change every year.
- **Every line in Breaking B's own words** (added 2027-01-01). Asked how every line was calculated, a model wrote one sentence, which took line 1's place and hid the claim's total. The amounts of each line, how they come about and the total are now written from the engine's amounts and steps. The model adds only what it says of one line without an amount, and nothing where the question asks how.
- **A local rule says so** (added 2027-01-01). A Local Coverage Determination (LCD) is one contractor's rule, and sets out its evidence at more length than its limits. A model told what a society recommends, from the evidence, as Medicare's limit. Passages of such a page now come only from before its evidence, proposed ones are left out, and the answer says that the rule is one contractor's. When these pages may be read is [decision 0088](0088-medicare-coverage-pages.md).
- **The search names the service.** "How often is this covered?" finds nothing on the web. The call that settles whether a question asks for a code also words the question for someone who does not see the claim, with the service and its code. That wording may hold only codes from the question or the claim, no amount and no address. It is used where the operator's settings let the code go to web search; otherwise the question goes as typed. Where the model words it no better than "this" or "the procedure", the code and description of the line it is about go with it, under the same rules (added 2026-12-31). The answer shows what was searched for.
- **Breaking B's price comes first** (added 2026-12-31). A question about the claim's price is answered with the engine's amounts even when the model finds no answer, and the web is not searched for it. A web page's amount is never given for a service the estimate prices.
- **An amount belongs to its line** (added 2027-01-01). Any amount of the estimate passed on any line, so a claim's total could be told as one line's. Each then counted only for its own line or the claim. The same review found questions about a secondary payer answered with what Medicare pays first, without saying so, and questions about a code that is not on the claim answered with the claim's amounts; both are now said.
- **Codes.** Up to eight are listed instead of five, with those for each body region when the person named none.

### Consequences

- Good: totals, shares and yearly changes are the engine's own.
- Good: a true statement about the code no longer passes for an answer about coverage.
- Bad: the model still judges whether a passage states the rule. A wrong judgment is possible, so each fact keeps its source.
- Bad: more questions reach the paid web search.
- Bad: the claim's code can go to web search with a question. The box says so beforehand.

## Related

- [Ask about this price](../ai-features.md#ask-about-this-price)
- [AI specification: asking about a price](../specification/ai.md#asking-about-a-price)
- [Decision 0074: the claim's total](0074-claim-total.md)
- [Decision 0080: what the box may look up](0080-what-the-ask-box-may-look-up.md)
- [Decision 0088: Medicare's coverage policy pages](0088-medicare-coverage-pages.md)
