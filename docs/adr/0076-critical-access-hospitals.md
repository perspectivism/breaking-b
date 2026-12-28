# 0076: A place of service for critical access hospitals

- **Status:** Accepted
- **Date:** 2026-12-27
- **Affected scope:** PS-01, PS-03, WS-03, EDI-02, ENG-03

## Context and problem statement

A critical access hospital can bill Medicare for its clinicians, under the optional payment method (Method II). Medicare pays it 115 percent of what the fee schedule would have it pay, and its reasonable cost for its own services ([Medicare Claims Processing Manual, chapter 4](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c04.pdf), 250.2, retrieved 2026-12-27). Breaking B priced such a clinician as at any facility, which is too low, refused type of bill 85x, and could not say why the hospital's own services have no price.

## Considered options

1. **A setting of its own, `criticalAccessHospital`,** beside the hospital outpatient department and the ambulatory surgical center.
2. **A yes-or-no question beside the facility setting.** One more question for every facility claim, where few hospitals are such hospitals.
3. **A payment system of its own.** It would repeat the physician fee schedule's and anesthesia's rules to change one factor.

## Decision outcome

Option 1.

- The setting means that the hospital bills for its clinicians. Where they bill for themselves, the facility setting already prices them.
- The physician fee schedule and anesthesia take their facility rates and one payment factor, 115 percent, after the deductible and coinsurance. Telehealth (modifier GT) is paid without it ([chapter 12](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c12.pdf), 190.6.1).
- What Medicare pays at cost has no estimate, with the reason `cost_based`, never $0.
- On an 837I claim of type of bill 85x, the revenue code tells the clinicians' lines from the hospital's own. The hospital's equipment, braces and supplies are priced from their fee schedule ("subject to fee schedule", [chapter 20](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c20.pdf), 110.2), or left to the contractor where it sets the price. The rest of what the hospital provides is paid at cost: it is flagged for review only when its code or a modifier is not in the code set, and holds back no other line's price.

### Consequences

- Good: the worksheet, REST API, MCP and bulk jobs give the same amounts by the same rules.
- Good: a claim without a hospital's own wage index needs no CMS Certification Number (CCN), so its job does not wait for one.
- Bad: Medicare's payment and the patient's come to more than the allowed amount, which the estimate has to explain.
- Bad: the hospital's own services stay without an estimate, since their price depends on its cost report.

## Related

- [Critical access hospitals](../payment-systems/critical-access.md)
- [Decision 0039: A hospital outpatient department is a setting](0039-opps-pricing.md)
- [Decision 0077: Nutrition fees serve the rest of their year](0077-nutrition-fees.md)
