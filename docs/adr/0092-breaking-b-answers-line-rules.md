# 0092: Breaking B answers what a line's result and one rule settle

- **Status:** Accepted
- **Date:** 2027-01-02
- **Affected scope:** AI-01, AI-04, AI-07, PS-04; F1

## Context and problem statement

Asked with a real model and real Medicare data, **Ask about this price** got these wrong:

- The artificial intelligence (AI) model explained why Medicare allows less than the fee schedule amount on a line where Medicare allows all of it.
- It said that a notice signed beforehand could let a hospital bill the patient for an item packaged into its payment.
- It did not say that the doctor cannot be paid for that item, and cited a list of codes from 2012.
- It said that a cane needs a written order, and not when the supplier must have it.
- Asked what a claim pays without a modifier, it "changed" the line to the modifier it already had, and listed every line as the same.

Each answer follows from the line's own result and one published rule, which Breaking B has.

## Considered options

1. **More instructions to the model.** They help with one wording and not the next.
2. **Send the rules to the model** and check more of what it says. A sentence can cite the right rule and still misapply it.
3. **Breaking B writes these answers itself**, as it already does for what the patient owes and which modifiers a line needs.

## Decision outcome

Option 3, with the rules also sent to the model for questions worded in ways Breaking B does not recognize.

- **A question that takes an amount for another than it is** is told what is so: that Medicare allows the whole fee schedule amount, that the amount is the charge entered, or that the line is not $0.00.
- **An item packaged into a hospital's or a surgical center's payment** is explained from the claim: which line's payment includes it, that the facility cannot bill the patient for it, and that Medicare pays nobody else for it.
- **When the written order is due** for durable medical equipment, prosthetics, orthotics and supplies (DMEPOS) comes from the Code of Federal Regulations, [42 CFR 410.38(d)](https://www.ecfr.gov/current/title-42/section-410.38) and CMS's [list of items that need the order before delivery](https://www.cms.gov/files/document/required-face-face-encounter-written-order-prior-delivery-list.pdf): before delivery for a code on the list, otherwise before the claim is sent. The list is in `data/ai/general-answers.json` with its effective date, which the answer states. For an earlier date of service, the answer gives the rule and does not say whether the code was on the list. For a line not paid as DMEPOS, it says that this rule does not apply.
- **A change the question names** is priced as the words say, whatever the model makes of it. A change that leaves the claim as entered counts as none. Only the lines whose amount changes are listed.
- **Attachments of the coverage database** are no source: they carry no date in force, so an old one reads like a current one.

These answers are labeled **Breaking B's answer**, link their sources and send nothing. A question about anything else, such as coverage, prior authorization, what an order must contain or another payer, goes to the model as before.

How often DMEPOS is replaced ([42 CFR 414.210(f)](https://www.ecfr.gov/current/title-42/section-414.210)) is sent to the model as a rule, not answered without it: the lifetime of an item can be set by CMS's instructions.

### Consequences

- Good: the answer is the same every time, costs nothing and works without AI.
- Bad: each rule is code and text to keep right when CMS changes it. The list of items changes with a notice in the Federal Register ([open item 121](../open-items.md)).
- Bad: a question worded in an unforeseen way still goes to the model.

## Related

- [Decision 0080: what the Ask box may look up](0080-what-the-ask-box-may-look-up.md)
- [Decision 0083: questions answered from amounts and rules](0083-questions-answered-from-amounts-and-rules.md)
- [Decision 0088: Medicare coverage pages](0088-medicare-coverage-pages.md)
- [AI specification](../specification/ai.md#asking-about-a-price)
- [AI features](../ai-features.md#ask-about-this-price)
