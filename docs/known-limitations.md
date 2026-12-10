# Known limitations

What Breaking B does not do. Each [payment system](payment-systems/README.md) lists its own limits.

- Estimates only, for Original Medicare Part B; no secondary payers.
- Rules needing claims history are reported, not guessed: for equipment, the months already rented, payments toward a purchase price, and the 36 months of oxygen.
- The $35 a month that insulin for a pump can cost the patient is counted on each line alone.
- Only some amounts can be compared with official ones: see [accuracy](accuracy.md), and [where it cannot be proven](specification/testing.md#where-accuracy-cannot-be-proven) with how each result says so.
- Percentages are rounded to the cent on each line, because no source states how Medicare rounds.
- Prices go back only as far as files the Centers for Medicare & Medicaid Services (CMS) still lists.
- Ambulance amounts come from files CMS calls informational.
- One contractor's schedule at first; other contractor-priced services stay unpriced.
- Uploaded files are read for pricing, not checked for conformance.
- A ZIP code CMS does not list is reported and never replaced by another one. You can price by state, typed as its two-letter abbreviation; counties and nearby ZIP codes are not offered yet.
- Search matches codes and the words of their descriptions; abbreviations and everyday words that no description uses are not matched yet.
- Batch jobs are not built yet: a request of more than 50 lines, over the Representational State Transfer (REST) application programming interface (API) or the Model Context Protocol (MCP), is refused and must be split.
- Breaking B makes no claim of compliance with the Health Insurance Portability and Accountability Act.
- One Current Procedural Terminology (CPT) license text is in force at a time: the one CMS showed most recently. If two CMS license pages ever showed different texts, accepting one would withdraw the other, and files behind the other page would wait.

## Related

- [Accuracy](accuracy.md)
- [Risks, assumptions and limitations](specification/risks.md)
- [Scope and exclusions](specification/scope.md)
