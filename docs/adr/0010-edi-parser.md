# 0010: In-house EDI reader

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** EDI-04, EDI-06 to EDI-14, RCN-04; B9, E2, G1

## Context and problem statement

Breaking B reads a few fields from electronic data interchange (EDI) claims. EDI-04 forbids X12-licensed sources and libraries that bundle X12 definitions, and every rule must cite a public source.

## Considered options

1. A small streaming reader written for this project
2. EDI.NET's generic streaming reader, which does not need bundled definitions
3. A full X12 library: forbidden

## Decision outcome

Option 1, as EDI-06 requires. It takes delimiters from the header, reads one claim at a time, keeps only [listed fields](0009-upload-privacy.md) and skips everything else.

EDI.NET was not chosen because the hard part is the cited field rules, which it would not supply, while its mappings and later versions would need checking for X12 content. Tokenizing is small, and owning it gives direct control over size limits. Its code was not read.

### Consequences

- Good: provenance is simple, and limits apply before anything is kept.
- Bad: delimiter and malformed-file handling is ours to fuzz-test (EDI-10).

## Related

- [Electronic claim references](../specification/dataset-inventory.md#electronic-claim-references)
