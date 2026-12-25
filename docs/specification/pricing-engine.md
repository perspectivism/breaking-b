# Pricing engine

How the engine turns a request into amounts and a trace, and in what order rules apply. Formulas and their sources are in the payment system documents under [Related](#related).

Abbreviations: ambulatory payment classification (APC), ambulatory surgical center (ASC), Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT), medically unlikely edit (MUE), Outpatient Prospective Payment System (OPPS), qualifying alternative payment model participant (QP).

## Contents

- [Shape](#shape)
- [Stages](#stages)
- [Payment systems](#payment-systems)
- [Rule precedence](#rule-precedence)
- [Scope of cross-line rules](#scope-of-cross-line-rules)
- [Scenarios and totals](#scenarios-and-totals)
- [Data gaps](#data-gaps)
- [Modifiers](#modifiers)
- [Location](#location)
- [The trace](#the-trace)
- [Entry points](#entry-points)
- [Related](#related)

## Shape

```text
Price(PricingRequest, Snapshot) -> PricingResult
```

A pure function: no clock, files, network or randomness. "Today" and every default are resolved before the call. All numbers are `decimal`. The snapshot is immutable and carries its bundle ID; the result records that ID, the engine version and the resolved inputs, so it can be replayed (ING-19).

## Stages

```mermaid
flowchart LR
  a[Validate codes and modifiers on each date] --> b[Find applicable payment systems]
  b --> c[Resolve required inputs]
  c --> d[Base amount per line]
  d --> g[Coding edits]
  g --> e[Adjustments, cross-line rules and charge caps, in each system's order]
  e --> h[Deductible and coinsurance]
  h --> i[Sequestration]
  i --> j[Totals, checks, trace]
```

A stage that lacks something withholds only what depends on it; later stages continue where they can.

## Payment systems

Each system is a strategy supplying its applicability, inputs, base amount and rule list:

| System | Base amount | Location from | Release |
| --- | --- | --- | --- |
| Equipment | Published state amount, rural where published | Beneficiary's residence | R1 |
| Ambulance | Published amount for the pickup area, plus mileage | Pickup ZIP code | R1 |
| Drugs | Payment limit times units | None (national) | R1 |
| Physician | Relative values, indices and factor | Service location | R2 |
| Anesthesia | Base and time units times the locality factor | Service location | R2 |
| Laboratory | Published rate | None (national) | R2 |
| Vaccine administration | Published locality rate times doses | Service location | R3 |
| Contractor schedule | The contractor's published amount | Its jurisdiction | R2 |
| ASC | Published rate, half wage-adjusted | Surgical center | R3 |
| OPPS | APC rate, 60 percent wage-adjusted | Hospital | R3 |

## Rule precedence

A rule declares its payment system, position, dates, exclusions and CMS source. Each system has its own order, so a discount can come before a charge cap in one and after it in another. Two rules of a system that could both apply at one position, with no declared relation, fail the engine's startup test; nothing depends on registration order.

Every system starts with validity on the date (CODE-04, MOD-03) and payment status (PS-08). A verified no-payment rule sets Medicare's payment to a known $0; the line's other amounts are still evaluated, and may be unavailable.

| System | Order, after validity and status |
| --- | --- |
| [Physician](../payment-systems/physician-fee-schedule.md) | Facility or non-facility amount and component; bilateral, assistant, co-surgeon; multiple-procedure reductions; imaging cap; practitioner type; participation; lesser of charge and adjusted amount; therapy assistant reduction, after cost sharing |
| [Anesthesia](../payment-systems/anesthesia.md) | Units times factor; personal, directed or supervised percentage; participation; lesser-of rule, if confirmed |
| [Equipment](../payment-systems/dmepos.md) | State, rural or former bidding area amount; new, used or rental month; lesser of charge and amount |
| [Ambulance](../payment-systems/ambulance.md) | Base rate or mileage; share for several patients; dialysis reduction; lesser of charge and amount |
| [Drugs](../payment-systems/part-b-drugs.md) | Limit times units, three decimals, rounded to two; lesser of charge and amount |
| [Laboratory](../payment-systems/clinical-lab.md) | Published rate; lesser of charge and rate |
| [Vaccine administration](../payment-systems/vaccine-administration.md) | Published rate; lesser of charge and amount |
| [ASC](../payment-systems/asc.md) | Wage-adjusted rate; terminated-procedure percentage; cut beside a pass-through device; lesser of charge and rate; multiple-procedure discount, applied last |
| [OPPS](../payment-systems/opps.md) | Packaging; wage adjustment; rural and quality adjustments; discounts and discontinued procedures |
| Contractor schedule | The rate, then the order of the system the code belongs to |

Then, for all: deductible, coinsurance or copayment (OPPS caps it), and sequestration on Medicare's share. Beside the result: the shortage area bonus, and a user-entered Merit-based Incentive Payment System percentage, whose position C1 confirms.

| Verified | Not verified |
| --- | --- |
| Physician payments are the lower of the charge and the **adjusted** amount, and bilateral pairs rank as one amount | Where participation and the 2027 visit-complexity increase fall against the reductions |
| The practitioner percentage applies to what a physician would be paid; the imaging cap comes after the reduction; the therapy assistant reduction comes right before sequestration |  |
| The dialysis reduction comes after the rural and other increases; the ASC discount comes last | How the 2027 same-day reduction combines with the others |
| ASCs rank by the lower of charge and amount | The order of terminated-procedure and lesser-of steps (ASC), and of OPPS adjustments |

Multiplying percentages is order-free until rounding, but ranking and caps are not. Where no CMS source settles a step by its milestone (C1, C3, E1, E2), the engine reports it as `not_implemented_in_release`, keeps the amounts that do not depend on it, and withholds those that do, with the reason beside them.

**Coding edits** are findings, and change no amount unless a CMS source documents the effect (ENG-10). They run before the rules across lines, as claims processing does, so a denied line takes no part in ranking. Three effects are documented and applied: a column two code of a procedure-to-procedure (PTP) pair is denied unless a modifier bypasses the edit, and units above an MUE deny the line, or every unit of the code that day. A denied line is allowed $0 and cannot be billed to the patient ([coding edits](../payment-systems/coding-edits.md)).

## Scope of cross-line rules

Lines are linked only by a recorded scope (ENG-09):

| Rule | Links lines with the same | Status |
| --- | --- | --- |
| Multiple surgery, endoscopy | Patient, physician or group, and session or day | Verified |
| Imaging | Patient, physician, session and day | Verified for 2012; C3 checks whether it now includes the group |
| Therapy | Patient, billing provider and day, across disciplines | Verified |
| Cardiovascular, ophthalmology | Patient, physician or group, and day; each apart | Verified |
| 2027 same-day visit and procedure | Patient, day, and practitioner or same specialty in the group | Verified |
| High-flow and portable oxygen | Patient, within 30 days; for modifiers QF and QB, the lines nearest in date | Verified; nearest in date is a convention |
| Dialysis trip and its mileage | Patient, day, and origin and destination | Verified that they go together; matching them this way is a convention |
| MUE, adjudication indicator 1 | Nothing: each line alone | Verified |
| MUE, indicators 2 and 3 | Code, patient, provider or supplier, and date, across claims in a file | Verified; within a request, its lines; across an 837P file's claims, the same patient and billing provider, earlier claims only ([claims linked in a file](../bulk-and-edi.md#claims-linked-in-a-file)) |
| PTP edits | Patient, provider and date: the lines of a request | Verified |
| ASC multiple procedures | Session | Verified |
| OPPS packaging | Claim | Verified for Q1 and Q2; composite criteria open until E2 |
| OPPS surgical discount | Session | Verified |
| Deductible | Patient and calendar year of service | Verified; the order within is a convention ([why](non-functional-requirements.md#design-values)) |

A worksheet is one patient and one practitioner, as its heading says; others need their own. **Session is never assumed:** when several same-day lines are subject to a rule scoped by session, the required inputs ask whether they share one. Until answered, the amounts that depend on it are unavailable as missing input.

## Scenarios and totals

A scenario is one complete, consistent answer. Dimensions stay separate and are never merged into one list:

| Dimension | Values | Shown |
| --- | --- | --- |
| Deductible | Met, not met | Both, when unknown |
| QP status, from 2026 | QP, not QP | Both, when unknown; each with its own deductible scenarios |
| Setting | Facility, non-facility | Both, when unknown; never summed |
| Date basis | Requested date, earlier rates | Side by side, when asked |
| Rate source | Breaking B's data, supplied rate | Side by side, when supplied |

A total adds amounts of one kind, system, setting, date basis and geographic basis. If a line is missing, it becomes a subtotal that says how many lines it includes and names the rest with their reasons.

## Data gaps

| Missing | Effect |
| --- | --- |
| **Base input:** code set, rate, geography | Estimate unavailable |
| **Adjusted input:** reductions, cost sharing, edits with a dollar effect | Dependent amounts unavailable; the rest stay |
| **Information only:** edits without one | Priced; the check is reported skipped |

An unavailable amount is null with a reason code, never zero. The reason-code catalog is data in the engine, so every channel shares its text (RES-04).

**Reference dates (ENG-12).** The latest earlier date whose data supports the full result, else the latest supporting the base amount. An encounter uses one date for all its lines if that date supports every line's split; otherwise each linked set gets its own and there is no encounter total.

## Modifiers

- A line has one ordered list. Up to four from an 837P, which the [CMS companion guide](dataset-inventory.md#electronic-claim-references) places in four positions; the institutional count is confirmed in E2.
- A CSV file uses columns `modifier1` to `modifier4`. Empty columns are ignored and order is kept.
- An invalid one flags the line and withholds its amount.

Combination rules verified so far:

| Rule | Source |
| --- | --- |
| Rental months: KH first, KI second or third, KJ fourth on | [Equipment](../payment-systems/dmepos.md#payment-categories) |
| JW only on its own line, beside one for the amount given; never with JZ; not when one unit covers dose and waste | [Drugs](../payment-systems/part-b-drugs.md#units-and-discarded-drugs) |
| Dialysis origin or destination `G` or `J` triggers the reduction | [Ambulance](../payment-systems/ambulance.md#dialysis-reduction) |
| Every anesthesia line needs a payment modifier | [Anesthesia](../payment-systems/anesthesia.md#who-performs-the-service) |
| A component modifier needs a code that splits into components | [Physician](../payment-systems/physician-fee-schedule.md#policy-indicators) |

An equipment combination with no published amount is flagged, not guessed.

## Location

With no location entered (WS-01):

| System | Result |
| --- | --- |
| Physician | National fee schedule amount, labeled |
| Drugs, laboratory | The amount; no location needed |
| Equipment | Asks for a location, unless CMS publishes the same amount for every state or by mail |
| Ambulance, anesthesia, ASC, OPPS, contractor schedule | Asks for a location |

## The trace

A list of steps, each with a rule ID, one operation, named inputs, a result and any rounding; the rule has the source. An input points to a file row, a user's entry or an earlier step (EXP-03). Text, the interface, exports and AI answers all render the same steps; a test recomputes every step from its inputs.

## Entry points

The engine prices for EP-02 to EP-05, EP-07 and EP-08. EP-06, EP-09, EP-10, EP-15 and EP-17 change the data it prices with. EP-11 reaches it only as a supplied rate the user chose. EP-01, EP-12 to EP-14 and EP-16 do not involve it.

## Related

- [Ambulance](../payment-systems/ambulance.md), [anesthesia](../payment-systems/anesthesia.md), [ASC](../payment-systems/asc.md), [drugs](../payment-systems/part-b-drugs.md), [equipment](../payment-systems/dmepos.md), [laboratory](../payment-systems/clinical-lab.md), [OPPS](../payment-systems/opps.md), [physician](../payment-systems/physician-fee-schedule.md)
- [API contracts](api.md)
- [Testing strategy](testing.md)
