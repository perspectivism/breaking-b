# 0059: Price only original claims

- **Status:** Accepted
- **Date:** 2026-12-21
- **Affected scope:** EDI-01, EDI-02, EDI-07

## Context and problem statement

Each 837 claim carries a claim frequency code in `CLM05-3` that says whether it is new or changes a claim sent before: `7` replaces an earlier claim, `8` cancels one, and `0` is a bill for services Medicare does not cover ([Claims Processing Manual, chapter 1](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c01.pdf), section 60.1.3, and the consistency edits for institutional claims under section 80.3.2, retrieved 2026-12-21). Breaking B read neither claim type's frequency, so it priced a void as a new claim, and counted a corrected claim twice when the claim it corrects was in the same file.

The two claim types differ:

- **837P:** the Medicare contractors' companion guides require `1` (for example the [CEDI 837P guide](https://cedi.wellpointfederal.com/documents/20124/298626/837P_CG_CEDI.pdf/53f5c638-c6c9-7da4-8969-497f16f136c2?t=1673042055965), Table 18, and the Noridian, First Coast and Palmetto guides, retrieved 2026-12-21).
- **837I:** the frequency is the last digit of the type of bill, and Medicare accepts replacements and voids. A stay or course of treatment may also be billed as a series, `2`, `3` and `4` (chapter 1, the consistency edits for institutional claims under section 80.3.2; section 50.2.3 gives the series for partial hospitalization). Those bills are originals. The same edits say `3` and `4` are not valid on prospective payment system bills, except skilled nursing facility bills; Breaking B does not check that ([open item 101](../open-items.md#decisions)).

## Considered options

1. **Keep reading every claim.**
2. **Price only original claims; skip the others with a reason.**
3. **Option 2, and offer in the app to price a replacement as an original.**

## Decision outcome

Chosen: option 2, decided by the maintainer.

- **837P:** `1` is priced. Any other value is skipped.
- **837I:** `1` to `4` are priced. `7`, `8`, `0` and any other value are skipped.
- **The reason:** the job report lists each skipped claim with its position and a message saying what the code means and, for a replacement, that sending it as an original claim (code `1`) prices it.
- **No fix in the app:** whether a replacement can be priced safely depends on whether the claim it corrects is in the same file, which only the sender knows. A skipped claim's fields are not kept, since raw uploads are never stored, so holding them for a fix would add stored claim data with no requirement behind it. Only its control number is kept, for matching remittances: a match must be certain (RCN-02), and a replacement may share its original's number ([decision 0009](0009-upload-privacy.md)).

### Consequences

- Good: a file with corrections or voids no longer inflates its totals.
- Bad: a replacement whose original was never sent is not priced until the sender changes its code.

## Related

- [Bulk pricing and EDI: claim frequency](../bulk-and-edi.md#claim-frequency)
- [Decision 0010: In-house EDI reader](0010-edi-parser.md)
