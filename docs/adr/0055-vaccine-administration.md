# 0055: Vaccine administration as a payment system of its own

- **Status:** Accepted
- **Date:** 2026-12-18
- **Affected scope:** PS-01, PS-05, ADJ-06, CPT-09, ING-04, ING-05, ING-20; F1

## Context and problem statement

Breaking B priced influenza, pneumococcal, hepatitis B and COVID-19 vaccines but not giving them, though the Centers for Medicare & Medicaid Services (CMS) publishes each locality's rates every year. The rates are in no file Breaking B loaded: neither the physician fee schedule nor the drug files has them. CMS's COVID-19 file names a column after a Current Procedural Terminology (CPT) code, which no file read so far did.

## Considered options

1. **Keep answering** that no supported system pays these codes.
2. **Add the rates to the physician fee schedule.** Its localities are the same, but its relative values, settings, participation rules, shortage bonus and coinsurance do not apply.
3. **A payment system of its own,** with CMS's locality rates taken as published.

## Decision outcome

Chosen: option 3, [vaccine administration](../payment-systems/vaccine-administration.md).

- **Two datasets.** The COVID-19 file is licensed content and needs its own gate; the other file has Level II codes only and loads by itself. The home payment, in both, is read from the second.
- **Codes as column names.** A file mapping can spread columns named after codes into rows. Without a license such a column is dropped, as a Level I row would be, and the release never records its name. Its filtered copy leaves the name and the amounts out. From a workbook no filtered copy is made, so the original is all that is kept, and removing CPT content deletes it.
- **Published rates, not recomputed ones.** The load check confirms that each code's rates fit one national amount times the locality's factor. The estimate takes the published rate.
- **Who bills** decides the method, and a line does not say. Breaking B prices the locality rate, leaves hospital outpatient departments to the outpatient prospective payment system, and reports other facilities as not checked.

### Consequences

- Good: the dose, the vaccine and the home payment can be estimated together, with no cost to the patient.
- Bad: a home health agency or a clinic that enters no setting sees a rate it is not paid; the estimate says so.
- Bad: rates start in 2026.

## Related

- [Decision 0016: payment systems and the first contractor](0016-payment-scope.md)
- [Decision 0052: preventive services without cost sharing](0052-preventive-services.md)
- [Part B drugs](../payment-systems/part-b-drugs.md)
