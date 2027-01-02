# 0044: Hospitals the OPPS impact file leaves out, priced from their Provider Specific File records

- **Status:** Accepted
- **Date:** 2026-12-13; a record from an earlier year, see [decision 0090](0090-yearly-wage-index-lists.md)
- **Affected scope:** PS-06, PS-OPPS, WS-01, ING-01, ING-02, ING-05; F1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

PS-06 prices a hospital outpatient line at the hospital its Centers for Medicare & Medicaid Services (CMS) Certification Number (CCN) names, with that hospital's wage index. [Decision 0039](0039-opps-pricing.md) takes the wage index from CMS's outpatient prospective payment system (OPPS) impact file, which leaves out children's and cancer hospitals and hospitals without claims in its base year, so those were not priced and hospital search could not find them by name ([open item 80](../open-items.md#decisions)).

CMS's OPPS Pricer 2026.2 prices every hospital, listed or not, from its outpatient Provider Specific File (PSF) record and the wage index tables of the inpatient prospective payment system (IPPS) final rule: the calendar year (CY) 2026 OPPS final rule applies the IPPS wage index of each fiscal year (FY), with its rural floor and 5 percent cap, to the calendar year of the same number (90 Federal Register (FR) 53448, section II.C). The PSF has no hospital names; CMS's monthly Hospital Enrollments on `data.cms.gov` names every enrolled hospital by CCN. Children's and cancer hospitals are also paid hold-harmless transitional outpatient payments, and cancer hospitals a payment adjustment, both settled through the cost report (Medicare Claims Processing Manual, chapter 4, 10.6.3 and 70).

## Considered options

1. **Work the wage index out as the Pricer does, from the PSF record and the IPPS tables; name the hospital from Hospital Enrollments.**
2. **Use the area's pre-reclassification wage index, as the fallback without a CCN does.** It is not the hospital's: it leaves out the rural floor, the imputed floor, out-migration and the cap, and the estimate would carry the fallback's label though the hospital is known.
3. **Keep them unpriced.** PS-06 asks for the hospital's wage index from its CCN, and most of these hospitals have one the Pricer can work out.

## Decision outcome

Option 1.

- **Sources.** A new source, `ipps-wage-index`, reads tables 3 and 4A from each fiscal year's IPPS final rule page: the wage index, reclassified wage index and, on a state's rural row, its imputed floor, by core-based statistical area (CBSA) and state code; and each county's out-migration adjustment. The FY 2027 archive holds each table twice, under the final rule's and the correction notice's names, so identical copies now count as one whatever their names ([data pipeline](../data-pipeline.md#source-definitions)). `hospital-enrollments` reads the monthly enrollments through the data catalog ([decision 0043](0043-catalog-discovery.md)). The `opsf` source gains the fields the Pricer reads: waiver and special payment indicators, actual, wage index and payment CBSAs, special wage index, state and county codes, and the supplemental wage index and its flag (chapter 4, 50.1).
- **Which hospitals.** A CCN the impact file for the year does not list, whose PSF record is in effect on the date, not waived, and of a hospital provider type (chapter 4, 50.1: 00 or blank, 02 to 05, 07, 13 to 17, 21 and 22). A waived provider's CCN is invalid; another provider type's line is not implemented.
- **Wage index, in the Pricer's order (`Opps2026RulePricer`).** Special payment indicator 1 or 2: the record's special wage index, used as it is, when the record is from the year of service. Blank: table 3's wage index for the actual CBSA in the record's state; the greater of it, the state's rural floor (the wage index of its rural row) and the state's imputed floor; plus the county's out-migration adjustment when the record names neither a wage index nor a payment CBSA; and, when the supplemental flag is 1, a decrease of more than 5 percent from the supplemental (prior year's) wage index capped at 95 percent of it, rounded to four places. Every step is in the trace with its file row. Indicators Y and D (reclassified) are not implemented: table 3's reclassified wage index for rural areas does not match the Pricer's, and the impact file covers most reclassified hospitals.
- **Rural sole community hospital.** Provider type 16, 17, 21 or 22 with a rural (two-digit) actual, wage index or payment CBSA, as the Pricer decides it.
- **Labels.** `psf_wage_index` says the wage index was worked out from the record. `cost_report_payments` says, for any children's (05) or cancer (13) hospital, that what Medicare pays it through its cost report is left out.
- **Search.** Hospital search adds the hospitals the PSF lists as paid under the OPPS, placed in their actual CBSA, by the name Hospital Enrollments gives them. One it does not name is found by its CCN or National Provider Identifier (NPI) and shown as having no name in CMS's lists (added 2027-01-02).

### Consequences

- Good: children's and cancer hospitals, and others outside the impact file, are found by name and priced with the wage index CMS's Pricer applies, each step sourced.
- Good: the IPPS tables and enrollments are public CMS files on hosts already allowed.
- Bad: a record changed since the impact file was made can give a different wage index from the impact file's for the same hospital; the impact file still wins where it lists the hospital.
- Bad: the wage-adjusted lines of reclassified hospitals outside the impact file, and the cost-report payments, are not estimated ([known limitations](../known-limitations.md)).
- Bad: no repository test yet compares the worked-out wage index with an official reference ([open item 87](../open-items.md#decisions)).

## Related

- [Decision 0039: OPPS pricing](0039-opps-pricing.md)
- [Decision 0043: Data catalog discovery](0043-catalog-discovery.md)
- [Decision 0090: CMS's yearly wage index lists](0090-yearly-wage-index-lists.md)
- [OPPS](../payment-systems/opps.md#how-breaking-b-prices-it)
- [Known limitations](../known-limitations.md)
