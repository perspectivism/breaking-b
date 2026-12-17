# 0050: A contractor's files are used only under its accepted terms

- **Status:** Accepted
- **Date:** 2026-12-17
- **Affected scope:** CPT-12, PS-09, ING-20; F1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

[Decision 0047](0047-license-checklist.md) let an Admin accept a Medicare contractor's terms of use as the license for the Level I rows of its files (CPT-12). The rest of each file loaded with no acceptance at all. First Coast's [terms of use](https://medicare.fcso.com/help-and-references/terms-use) permit copies "for personal, noncommercial use only"; other copying needs its written permission. Loading the files on every deployment, whatever its use, left the operator's acceptance of those terms implicit. The maintainer asked on 2026-12-17 for First Coast to be opt-in.

## Considered options

1. **Use a contractor's files only while an Admin accepts its terms on the Licenses page.**
2. **Keep loading the Level II rows without an acceptance.** Simple, but a deployment would copy and use the files without anyone accepting the terms they are offered under.
3. **Drop the contractor's files.** Status C codes in Florida would stay unpriced.

## Decision outcome

Chosen: option 1, because the operator then accepts the terms before the files are copied, and an operator who accepts them keeps the prices.

- **Definitions.** A definition with `terms.license` is a contractor's: its terms are read and kept under the dataset's id, as before, and now a release is held for its license until an Admin accepts the text the page shows. Nothing is downloaded meanwhile. When the page cannot be read, the text last read stands, as for the Level I rows.
- **Licenses page.** The contractor's terms are accepted on their own, without the AMA license. Its Level I rows still need both, and CPT content kept.
- **Pricing.** A view, `release.accepted_terms`, lists the datasets whose terms acceptance holds for the text read last. Pricing reads it at every refresh, as it reads the dental and taxonomy confirmations, so a withdrawal or a changed text stops the contractor's fees within a minute. Such a line gets `source_authorization_missing`, which offers a supplied rate.
- **Withdrawal.** Ingestion deletes every row of the dataset and every archived file of it, under the dataset's lock, and publishes a new bundle. Accepting again downloads the files again, as for any published release whose archived file is gone.
- **Existing installations.** Migration 0053 asks for that removal where First Coast's files were loaded and no acceptance holds.

### Consequences

- Good: no deployment copies or uses First Coast's files until its operator accepts First Coast's terms.
- Bad: a new deployment prices Florida's status C codes only after an Admin accepts the terms; until then they are left to the contractor, as in other states.
- Bad: whether a deployment's use is Medicare, noncommercial use under the terms stays the operator's decision; Breaking B records the acceptance, not the use.

## Related

- [Data licensing](../data-licensing.md#terms-of-each-source)
- [Contractor fees](../payment-systems/contractor-fees.md)
- [Decision 0037: contractor fees](0037-contractor-fees.md)
- [Decision 0047: license checklist](0047-license-checklist.md)
