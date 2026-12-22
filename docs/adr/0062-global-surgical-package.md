# 0062: Visits in a surgery's global package

- **Status:** Accepted
- **Date:** 2026-12-22
- **Affected scope:** ENG-03, ENG-09, MOD-03, PS-05

## Context and problem statement

A surgery's fee schedule amount pays for the surgeon's visits in its global period: from the day before a major surgery (global period 090), or the day of a minor one (000 or 010), through the days after it (Medicare Claims Processing Manual, [chapter 12](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c12.pdf), 40.1.A, 40.1.C and 40.1.E). A visit billed with a modifier that CMS pays apart (40.4) is paid separately, and so are diagnostic tests (40.1.B) and other physicians' services. Breaking B paid every visit entered with such a surgery in full.

The engine can tell a visit only by its CPT code. The repository holds no CPT codes ([decision 0021](0021-payment-modifiers.md)), and the relative value file marks no service as a visit.

## Considered options

1. **Leave every line priced** and say the package is not checked.
2. **Take a line shaped like a visit** (global period XXX, multiple procedure indicator 0) as one, and leave it unpriced beside a surgery. Many other services have that shape.
3. **Use the visits an Admin confirmed** for the 2027 same-day reduction: the office and outpatient visits CMS's instruction names, read while CPT content is enabled ([decision 0021](0021-payment-modifiers.md)).

## Decision outcome

Option 3.

- **In the package:** a confirmed visit, without a confirmed modifier for separate payment or the 2027 same-day modifier, entered with a surgery by the same practitioner whose window holds the visit's date: the same day for 000, that day through 10 days after for 010, the day before through 90 days after for 090. The line is unpriced with `in_global_package`, naming the surgery's lines.
- **Partly checked:** every other line that is not a diagnostic test (professional and technical component indicator 1 to 4, or multiple procedure indicator 4, 6 or 7), since a surgery on an earlier claim may hold it; the check says this needs claims history.
- **Therapy threshold:** a therapy service (multiple procedure indicator 5) is partly checked too: the KX threshold and the targeted medical review threshold count a beneficiary's earlier therapy claims (chapter 5, 10.2 and 10.3).

### Consequences

- Good: a visit priced beside its surgery's package is no longer paid twice, and nothing is guessed from a row's shape.
- Bad: visits other than the confirmed office and outpatient ones, such as hospital visits, are still priced beside a surgery, with the partial check as the only sign. Until an Admin confirms the visits, none is found.

## Related

- [Physician fee schedule](../payment-systems/physician-fee-schedule.md)
- [Decision 0021: CPT payment modifiers](0021-payment-modifiers.md)
- [Known limitations](../known-limitations.md)
