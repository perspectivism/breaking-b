# Pricing explanations

How to read an estimate: its amounts, why one is missing, and where every number comes from. The engine described here is in `src/BreakingB.Engine`; the [worksheet](#the-worksheet) in the web app, the [Representational State Transfer (REST) application programming interface (API)](api.md) and the [Model Context Protocol (MCP) server](mcp.md) serve it.

CMS is the Centers for Medicare & Medicaid Services; CSV is comma-separated values.

## Contents

- [The worksheet](#the-worksheet)
- [Reading the result](#reading-the-result)
- [Amounts](#amounts)
- [What the patient and Medicare pay](#what-the-patient-and-medicare-pay)
- [Step-by-step math](#step-by-step-math)
- [Several lines](#several-lines)
- [When something is missing](#when-something-is-missing)
- [Estimates as of an earlier date](#estimates-as-of-an-earlier-date)
- [As published on a date](#as-published-on-a-date)
- [Other dates](#other-dates)
- [Your own rate](#your-own-rate)
- [Charge review](#charge-review)
- [Checks](#checks)
- [What Medicare does not pay](#what-medicare-does-not-pay)
- [Related](#related)

## The worksheet

One worksheet prices one line or a whole visit. Add lines from [search](search.md), or with **Add a line** and the code. The empty worksheet says what to do first, and **Help** lists the four steps. Screenshots on this page use synthetic test data, not CMS amounts.

![The search box above a line for a synthetic cane with its description, its Medicare rate of $100.00, its code, modifier, date and units, and the charge field the code needs.](screenshots/worksheet-fields.png)

### Fields

Each line has its code, modifiers, date of service (today by default) and units (1 when empty). Other fields, such as the charge or the rental month, appear only when the code needs them, each with **Why am I being asked this?**: the reason, the rule that asks (unless the reason already says it) with links to its CMS sources, and the published value that made the rule apply, such as a fee schedule category, with its file and row.

The rental month is a choice of the months that Medicare pays alike, such as **Months 4 to 13**, or whether a nutrition pump is past its 15 months; once KH, KI or KJ on the line gives it, the choice gives way to a line that says so, and it stays, with what to change, where the two disagree. Screen readers announce the fields as they appear.

Under a line come its description, its available pricing dates and what its modifiers and units mean for it. [CMS's coverage indicator](#what-medicare-does-not-pay) and the code's own [coding edits](payment-systems/coding-edits.md#a-codes-own-edits), its medically unlikely edit (MUE) and whether it is an add-on code, fold under **Coverage and coding edits**, for reference; **Not covered** shows without opening it.

### Modifiers

Type them separated by spaces, or choose from the list the field opens: each modifier with its description, first those the code's rate needs, marked **Recommended for this code**, then others that have an amount of their own, marked **Changes the rate for this code**, then every modifier in effect that matches what you type.

CMS's file lists Level II modifiers only; while the web app shows CPT content, the list also has the CPT modifiers Breaking B prices with, from the lists an Admin confirmed and the physician fee schedule, each with what it does. A modifier in neither can still be typed: if it stops the price, the line says why.

Choosing one that the field already has removes it, and one written twice is dropped when you leave the field or price the claim.

When a line has no rate without a modifier, the line and the estimate name the fewest that give one; **Add NU and reprice** adds it in one press, or both where CMS publishes amounts only for two together, such as KF and NU.

### Medicare's rate

Each line shows its fee schedule amount as soon as it has what it needs, so you can see it while you enter your charge; until then the line says what to add.

A rate that could not be read is asked for again every few seconds, and so are the fields the line needs; until they are there, the rate is dimmed. It is the amount the estimate uses.

A line Medicare denies, such as for too many units, says **Denied** and why instead. At a hospital or a surgical center, a part that still lacks an answer is named under the other's rate, such as "needs a location". A part packaged into another service on the claim shows no rate, only "not paid separately". What Medicare pays, what the patient pays and the math come with **Price claim**.

### Place of service

Always shown; it changes the rate of some services: not known (both the facility and the non-facility rate), office, facility, or ambulatory surgical center for a code on CMS's ASC lists.

In a center, the physician's line takes the facility rate and the center's own payment is a separate estimate with its own totals; the worksheet then asks for the center's core-based statistical area (CBSA), which its amount needs; left blank, the CBSA the ZIP code lies in is used where it lies in only one, labeled as approximate ([ambulatory surgical centers](payment-systems/asc.md#how-breaking-b-prices-it)).

**Hospital outpatient** works the same way, for a code CMS's outpatient addendum lists: one box, **Hospital**, searches by name, CMS Certification Number (CCN) or National Provider Identifier (NPI). Choosing a hospital enters its CCN, which sets its wage index, with its name under it; a CCN typed whole is named the same way. For a hospital that is not listed, its county, or the ZIP code's area, gives a labeled fallback ([hospital outpatient departments](payment-systems/opps.md#how-breaking-b-prices-it)).

For either setting, the county box searches CMS's county to CBSA crosswalk for the year of service by county and state, or Federal Information Processing Standards (FIPS) code, and enters the CBSA; you can also type the CBSA itself. In Connecticut it lists the planning regions CMS's crosswalk names.

**Critical access hospital** is for a hospital that bills Medicare for its clinicians: each is priced at the facility rate, with what Medicare adds, and the hospital's own services say **Paid at cost** ([critical access hospitals](payment-systems/critical-access.md)).

![The setting and place of service set to Hospital outpatient (19, 22), and "synthetic" typed in the Hospital box, which lists two synthetic hospitals with their CCNs.](screenshots/worksheet-hospital.png)

### Location

One ZIP code serves every line, and a claim needs it: where a service was given sets most rates. It is found while Breaking B is still starting; rates follow once all prices are read. Where CMS's file does not list it, the worksheet says so, asks you to make sure it is correct, and never uses another ZIP code.

Under it stand the state, the locality and the A/B MAC, the Medicare contractor for Part A and Part B claims, by name and, in parentheses, Part B number (its Part A number is another); most durable medical equipment, prosthetics, orthotics and supplies (DMEPOS) are billed to a DME MAC instead.

A ZIP code that could not be looked up is looked up again every few seconds. Counties and nearby ZIP codes are not offered yet.

### Deductible

The Part B deductible has its own box, one for each calendar year, and can be set for each calendar year the lines cover: not known, met, not met, or partly met with the amount remaining.

### Who provided the services

Under the lines, when one is priced on the physician fee schedule or for anesthesia; it names the lines whose rate it can change: the practitioner (a physician when not set), Medicare participation (participating when not set), whether the clinician is a qualifying Alternative Payment Model (APM) participant, and a Merit-based Incentive Payment System (MIPS) adjustment, which is used as entered and labeled not verified.

When the qualifying status is not known, each payment system shows both estimates, each with its own totals; the facility and non-facility rates are shown side by side the same way. When every line's setting or status is entered, there is one set of totals, as entered.

A shortage area bonus is shown under its line, apart from the totals, since Medicare pays it quarterly.

### Typed values

Codes are five letters or digits; typing stops at five, and a longer paste or drop is refused whole, keeping the field as it was.

Spaces around a value are dropped, codes and modifiers are kept in uppercase, ZIP codes keep leading zeros, and amounts accept a pasted `$` and thousands separators. A number field ignores keys that can never be right, such as letters; a comma or point out of place stays, with the field's message, since dropping it would make another number. Each field's message is the one the REST API and MCP give.

### Price claim and Reprice claim

One action prices the whole worksheet (<kbd>Ctrl</kbd> or <kbd>Cmd</kbd> + <kbd>Enter</kbd>), because one line can change another's amounts.

Only an empty worksheet or a malformed value stops it; missing information prices as a labeled or unavailable estimate. While it runs, the fields are locked and readable, and **Cancel** returns to editing at once; an answer that arrives after Cancel is ignored. A failed request keeps every edit.

### Changes after pricing

After pricing, a changed field shows **Changed** and a new line **Added**; a marker clears when the value returns to what was priced. A removed line leaves the table at once.

While edits are pending, the amounts are labeled **Last priced estimate**. Changing the values back to what was priced makes the estimate current again, with no new request. With every line removed, no estimate shows.

Changing a line's code clears the inputs tied to the old one (modifiers, units, charge, rental month, patients). After a reprice, a line you did not edit whose amounts changed, for example because another line no longer uses the deductible, says **amount changed after repricing**.

### Paste rows and Import CSV

Rows copied from a spreadsheet, or a CSV file, add lines; the first row must name the columns. Both first show an example of the rows, which can be downloaded and filled in.

Only code, modifiers, units, date of service, ZIP code and charge are kept; every other column is dropped in the browser and never sent.

A preview shows each row with its number, column letters and any cell that fails its check, and only rows that pass are added, up to 50 lines. Added lines then work like typed ones: a refresh brings them back, and [**Ask about this price**](ai-features.md#ask-about-this-price) answers questions about them. Only a claim opened from a [bulk job](bulk-and-edi.md) says **Imported**: it is never kept in the browser, and its amounts and dates are never sent to AI.

### Export CSV

**Export CSV** downloads the estimate on screen, one row per line and estimate, with the inputs, the primary description, the coverage indicator and its source, the payment system, setting and qualifying APM participant status, amounts, whether no deductible or coinsurance applies (`cost_sharing`), date basis, reasons and note; an unavailable amount is blank.

The `estimate` column tells the estimate for the requested date (`requested`) from one with earlier rates (`provisional`) and one with a rate you chose (`supplied`). A line without an amount is in the later ones only when they say more of why. The trace and its sources are in **Copy calculation** and the API. While edits are pending, each row says **Last priced estimate**.

### Printing

The browser's own print, or its PDF, has the claim as entered, the estimate under every fee schedule with what it assumes, and what you opened of it, without the page's controls and always in the light colors. A [bulk job or a payment check](bulk-and-edi.md#results-and-downloads) prints too.

### Drafts

The worksheet's inputs are saved in this browser tab for refresh recovery, for the signed-in account only; after a refresh it shows **Your claim was restored** and waits for **Price claim**.

A date of publication still half typed is not brought back, and an answer about the whole claim that is wrong says so at once: a wrong ZIP code or MIPS percentage holds back every rate.

**New claim** deletes the draft; **Undo** under it, or <kbd>Ctrl</kbd> or <kbd>Cmd</kbd> + <kbd>Z</kbd> outside a text field, brings the worksheet and its estimate back until a line is added. **Sign out** clears the worksheet in every open tab, and a draft saved before a sign-out is never restored.

## Reading the result

The result reads in the same order every time:

![An estimate for a synthetic cane with the estimated total and who pays it, a note that the Part B deductible was not entered, the allowed amount of $80.00, who pays it if the deductible is met and if none of it is paid, an Attention note naming the rental check it needs claims for, and the math: the amount Medicare allows and, if the deductible is met, what the patient and Medicare pay.](screenshots/results.png)

1. **Estimated total** first: what Medicare allows for the whole claim, with how many fee schedules it adds up and, where the shares add up to it, what Medicare pays, the federal cut and what the patient pays.

   Where the shares come to more or less than Medicare allows, the total says why: on a claim that is not assigned, the patient can owe up to the limiting charge; Medicare pays a critical access hospital 15 percent more for its clinicians; it pays less of its share for a therapy assistant's service; and an entered quality payment adjustment changes its payment.

   The total and each share are a range while an answer or the deductible is missing, with **Answer “Which one applies?” below to narrow it.** where that question is open and **Fill in “Part B deductible” above to narrow it.** where the deductible is missing, and the panel beside the lines shows it too. A line with no amount is left out and named.

   At a hospital outpatient department or an ambulatory surgical center there is one total for each claim, **Hospital’s claim** (or **Surgery center’s claim**) and **Clinician’s claim**, never added together; a line paid to both is on both ([ADR 0074](adr/0074-claim-total.md)). What another provider bills has a claim named after who bills it, which says what it is priced from: **Equipment supplier’s claim**, and for a surgery center's patient also **Laboratory’s claim**, **Ambulance supplier’s claim** and **Vaccine provider’s claim**.

   The panel beside the lines shows them all, each with the lines it leaves out and why and, where the window is high enough to keep the buttons in view, who pays it once that is certain. The hospital's claim can hold an amount from the physician fee schedule, marked **Paid to the hospital**: Medicare prices some hospital services, such as therapy, from that list. Printed, the estimate starts a sheet of its own.

2. **The claim, line by line**, for a claim of several lines: each line's code and modifiers, the fee schedule it is priced from and what Medicare allows for it, adding up to the total. A line with no amount says why: **Not covered** where CMS marks its code so, with the mark the line has in the worksheet, what to enter or correct where that gives it one, such as **Needs a modifier**, **Check the units** or **Check the code** for a code not valid on the date, **Prices not loaded**, **Not published yet**, **No published rate**, **Paid at cost**, **Not paid** or **Not paid separately**, and **No amount** for any other reason.

   While a question is open, such as where the service was given, the line has its range.

   At a hospital or a surgical center each claim has its own list, such as **Hospital’s claim, line by line**, which also says which part of a test that claim is paid for: the test itself, or reading its results. Select a code to go to that line's details. A claim of more than ten lines shows ten, and the rest with **Show all**; paper has every line.

3. **Breakdown by fee schedule**, the amounts for each payment system; two sit side by side on a wide screen; more, or several on a phone, are rows that each show their amount and open in turn. An amount that the place or the clinician's status does not change is shown once, without naming either.

   When one of them is not known and each answer has its own amount, **Which one applies?** above them offers the answers as buttons, and only the amount that applies stays; the amounts change in place and nothing else moves. The question stays too, with your answer marked: press another answer to change it, or **Not sure: show both**.

   When the Part B deductible was not entered, a note above the amounts says so once, explains that both cases are shown, and offers **Enter the deductible**, which goes to the first year not entered. When it was entered, the note says what for each year, such as "$20.00 left", and that the lines pay it first, in date order; at a hospital or a surgical center, that the lines on its claim pay it before the others.

   Then the allowed amount, the estimated Medicare payment and the estimated patient responsibility, each with how many lines it includes ([several lines](#several-lines)). Below them are the date of service and its basis, whether the amount is priced for the location entered or national, and the defaults assumed, each naming its lines unless it is about them all.

   The **Attention** list holds only what could change an amount or leave it incomplete, naming the check it comes from, the amounts it affects and a next step where one exists, such as **Choose another date**.

   A fee schedule with no amount for any line says why once, such as **Needs the rental month**, with the button for the next step, in place of the amounts.

4. **Who pays the allowed amount** splits it into what Medicare pays, the reduction to Medicare payment (sequestration, which the provider absorbs) and what the patient pays, with one bar per deductible case: **If the deductible is met** and **If none of the deductible is paid**. It is drawn only when the three add up to the allowed amount for the same lines, without any that could not be priced, and then its amounts are the Medicare and patient totals, written once beside the bar instead of again above it; otherwise the totals show them.
5. **Each line**, with its fee schedule amount and, when the payment system has more than one line, its own allowed, Medicare and patient amounts (with one line they are the totals above), where the rate came from (the dataset's name, release and the dates it is effective for), the coverage indicator, charge review, and any CMS reference amount, labeled _Reference only, excluded from Medicare totals_.
6. **Show the math** opens the [math](#step-by-step-math): one equation for each change to the amount, then who pays in each deductible case. Selecting a number shows where it came from right under its equation: the release, field, row and file, with a link; the checksum and retrieval date are under **File details and archived copy**. **Rows used from Medicare's files** lists the fields of each source row the calculation used, with their positions; selecting a value there returns to its number. **Show every step** lists each step as the engine worked it out. **Download archived copy** appears only where the file's terms permit serving it, and permission is checked again on each download; otherwise the citation says why.
7. **Copy calculation** copies the line's amounts, labels, steps, each with the name of what it works out, and citations as plain text. Nothing is stored.
8. When AI features are on, **Ask about this price** answers a question about the estimate from its steps, its reasons, labels and checks, and Centers for Medicare & Medicaid Services (CMS) documents, also for a line that could not be priced, and finds codes ([AI features](ai-features.md#ask-about-this-price)).
9. **Checks**, **Charge review**, [**Compare dates**](#other-dates) and **Documents** follow, then the note that this is an Original Medicare Part B estimate.

On a phone, the same result reads in one column:

<img src="screenshots/results-phone.png" alt="The same estimate at phone width in one column, with the estimated total, the deductible note, the allowed amount, who pays in each deductible case, the Attention note, the line and the first equations of the math." width="300">

When nothing can be priced, the result is **Estimate unavailable**, with the reason, the available pricing dates and only the next steps that exist, such as an [estimate as of an earlier date](#estimates-as-of-an-earlier-date), which appears beside the requested-date amounts until **Show only the requested date**.

## Amounts

| Amount | Meaning |
| --- | --- |
| Fee schedule amount | What CMS's fee schedule gives for the line, units included, before any reduction or cap |
| Allowed amount | What Medicare bases payment on, after reductions and, where CMS pays the lesser of the two, the charge |
| Estimated Medicare payment | Medicare's share, after sequestration |
| Estimated patient responsibility | Deductible and coinsurance |

Each is available, available both ways (if the deductible is met, and if none of it is paid), or unavailable with a [reason code](reference/reason-codes.md). **An unavailable amount is never zero.** A zero is shown only where a verified rule says Medicare pays nothing. An amount marked _before edits_ could still change: the edits it names could not be evaluated.

These are estimates of published prices, not payments: Medicare decides those from the claim and the patient's history.

## What the patient and Medicare pay

```text
  Allowed amount
- deductible applied
- coinsurance (20 percent of the rest)
= Medicare payment before sequestration
- sequestration (2 percent of that)
= Estimated Medicare payment

  Estimated patient responsibility = deductible applied + coinsurance
```

The percentages, each year's deductible and the limit on insulin's coinsurance are dated and cited in `data/rules/policy.json`; a new year's deductible [loads from the notice that sets it](adr/0078-yearly-values-from-documents.md). Sequestration does not change what the patient owes, except on a claim that is not assigned: there it lowers what Medicare pays them, so they bear it. [Some drugs](payment-systems/part-b-drugs.md#payment-formula) have a lower coinsurance, a limit on it, or no deductible. [Preventive services](payment-systems/physician-fee-schedule.md#preventive-services) have neither. The estimate then says **No deductible or coinsurance applies, so the patient pays nothing.**, once above the bar when it is true of every line, else on those lines; on a claim that is not assigned, where the patient can owe the rest of the charge, it says only that neither applies.

When you do not say how much of the deductible is left, both cases are shown, except for a line that earlier ones leave nothing of it to: it has one amount. What you enter counts for its calendar year only. Across lines, each year's balance is drawn down by date of service, then in the order entered, and a facility's claim draws on it before the others: the patient has one deductible, whoever bills. On a hospital outpatient claim CMS sets the order instead: the service with the highest coinsurance percentage first, and of equal ones the order on the claim, whatever their dates, and the claim's services under other fee schedules last ([Cost sharing](payment-systems/opps.md#cost-sharing)). When an unanswered question about an earlier line decides how much is left, the line has no split yet, and its reason names the question. Between claims, Medicare uses the order in which it processes them, which no estimate can know, so that order is labeled as assumed.

On a line that a [modifier says Medicare does not cover](payment-systems/README.md#modifiers-that-say-medicare-does-not-cover-a-line), Medicare pays $0 and the patient owes nothing or the whole charge, so the patient can owe more than Medicare allows.

## Step-by-step math

The math opens short. Steps that lead to one change are written as one equation, such as `$100.00 × 60% × 0.9 + $100.00 × 40% = $94.00` for a hospital's wage index, with the same equation in words under it. Steps that change nothing are left out: times 1, minus $0.00, or a limit that was not reached. An amount with more than four decimals is written to four and marked `≈`; the calculation keeps them all. Each deductible case starts with what the patient and Medicare pay.

**Show every step** has the full list, as **Copy calculation**, the API and MCP do: each step under its rule, with its formula in names, then in numbers, its result, and whether it was rounded. Where CMS publishes an amount it calculated, such as an ambulance amount or an anesthesia conversion factor, a note beneath says in words how CMS sets it, with its source; the estimate still uses the published amount, and ingestion recomputes it before use where the release has the inputs ([Checks](data-pipeline.md#checks)). Each number leads to its source:

| Source            | Shows                                                 |
| ----------------- | ----------------------------------------------------- |
| A CMS file        | Dataset, release, file, row and field                 |
| A contractor file | The same, for a Medicare contractor's own fees        |
| Your entry        | Which input                                           |
| An earlier step   | Which step, and which line if another                 |
| Law or CMS notice | The document and the day it was read                  |
| A rule            | The [rule](reference/rule-coverage.md) that states it |
| A supplied rate   | Where you said it is from                             |

## Several lines

Lines entered together are priced together. A rule across lines links only those in the scope CMS documents, and each keeps its own date of service.

A total adds one kind of amount within one payment system and setting, for one payee where a facility and a clinician are each paid. It is unavailable, with subtotals instead, when:

- a line has no such amount;
- lines are estimated as of different dates; or
- some amounts are national and some local.

Beside each total or subtotal: how many lines it includes. When a line has no such amount, the sum of the others stands in the total's place, marked **Subtotal**. A line with no estimate at all is named once, above the payment systems, with **Why line N has no estimate**, which moves to its reason and next steps; a priced line left out of some amounts is named under its payment system's totals. If a line cannot be priced, the rest are, and the Medicare and patient shares are labeled _for priced lines only_, once, naming every line left out.

A code that only a facility's payment system lists and pays, such as a hospital clinic visit, is not priced in another setting: the line and the result name the setting that lists it (`setting_needed`, or `setting_not_listed` when another setting is entered), and **Change the place of service** moves to the **Setting and place of service** field. A code a facility's payment system lists without a fee schedule amount, such as an inpatient-only procedure or a packaged service, names each facility list's status for it instead (`facility_list_only`). A code the ambulatory surgical center list leaves to the Medicare contractor asks for the setting like any listed code.

## When something is missing

| Missing for the date of service | Effect |
| --- | --- |
| Code set, rates or place | No estimate for the line |
| Data for a reduction, or cost sharing | Only the amounts that depend on it are unavailable |
| Data for a check that changes no amount | None; the check is listed as skipped |

The dates that can be priced are worked out from the releases loaded. A gap between releases is shown as a gap.

When CMS lists a release that covers the date and your account may load it, the result offers **Load data and reprice**: in one step, every file the line's payment rules read for the date loads with the same checks as scheduled loading, and the worksheet prices again once it is ready ([decision 0045](adr/0045-one-click-data-and-grounded-gaps.md)). Otherwise the result says whether the data is loading, needs an Admin's review, or must be loaded by an Admin. The **Medicare data** page lists every release and which dates are ready to price ([data pipeline](data-pipeline.md#loading-on-demand)).

When an Admin has turned web lookup on, a line missing a code's description, a rate that loaded data cannot give, or, for a service Medicare does not pay, a provider's price also offers **Look up … on the web · Paid lookup**, after every other step. With several such lines, **Look up missing information** covers them in one preview. See [web lookup](ai-features.md#web-lookup).

## Estimates as of an earlier date

If data is missing for the date of service, Breaking B can offer an estimate with everything as of an earlier one: the latest that supports the full result, or else the fee schedule amount. It names the date first, and you choose. Newer data is never used for an older date. A line that has such an earlier date still asks for what the estimate needs, such as the rental month.

Several lines share one date if any supports them all; otherwise each linked set has its own, and there is no total. A date you accepted is kept while its data is loaded, and never silently replaced.

It is not offered where the earlier date would give no amount either, for prices the contractor sets, for a code or modifier known to be invalid on the date of service, or across a change of method this version cannot calculate. Across a calendar year, the deductible you entered no longer applies: both cases are shown, and the estimate says why.

## As published on a date

A publication cutoff checks an older estimate or a payment; it is not the date of service. The worksheet has none: it is **Compare with the rates of an earlier day** on a [payment reconciliation](bulk-and-edi.md#payment-reconciliation), and `publishedAsOf` in the REST API and the MCP server. It prices with what CMS had published by that day, whenever Breaking B loaded it, so a later correction is left out; a table published in parts, such as a coding edit table, counts once every part CMS had published by then is loaded. The date of service still decides which release applies. A release without a publication date counts from the day Breaking B first saw it; if that is after the cutoff, the result says it was left out, and so does a line it leaves without an estimate. A cutoff before the first release is refused. It shows what CMS had published, not what a contractor used on a claim.

## Other dates

A comparison prices the same lines on other dates, with the data the result used, as if each were the date of service. Supplied rates and reference dates are left out.

- **Two dates:** both allowed amounts, the difference, the percentage change of the first, and what changed in the math, such as a new release's published amount.
- **A date range** (at most ten years): an estimate from each day on which something it reads can change, such as a release starting or ending, a policy parameter, a code added or ended, or a laboratory test's row taking effect within its quarter. Days whose estimates are the same join into one span; a span with no estimate is a gap, with the reason. A range with more than 60 such days is refused.

In the web app, **Compare dates** under the result compares the inputs last priced. Two dates give a table of each line's code and amounts, with the difference and the change marked + or −, and what changed. A year with one physician rate for every clinician, as before 2026, is compared with each rate of a year that has two. A range adds a step chart of the allowed amount for each payment system, with gaps shaded, above a table of the same spans.

![Compare dates over 2026-01-01 to 2027-03-31, with a step chart of the allowed amount rising from $100.00 to $110.00 and a shaded gap with no estimate, above a table of the same spans and their releases.](screenshots/compare-range.png)

## Your own rate

Where a rate is all that is missing, you can supply one. It replaces only the rate, every other rule still applies, and the result appears beside the default one, labeled. It is refused, with the reason, if the code is not valid on the date, if something else is missing too, such as a modifier or ZIP code, if its payment system, type, setting or state does not match the line, if rules it needs are missing, or if a rate found on the web cannot be traced to its page.

In the worksheet, choose **Use your own rate** where the result offers it, and enter the fee schedule amount for one unit, such as your Medicare contractor's published rate. If no fee schedule Breaking B prices lists the code, also choose the payment system the rate is for. After **Reprice claim**, the estimate using your rate appears under **Estimate using your supplied rate**, marked **Your supplied rate**; a rate that was refused says why under **Your rate**, on the line and, when nothing could be priced, under **Estimate unavailable**. The rate is saved with the draft in this browser tab and never on the server; **Remove your rate** takes it off the line, and changing the code clears it.

A rate found by [web lookup](ai-features.md#web-lookup) can be used the same way: tick **Use this rate** under the finding. The line then shows **Rate from web lookup**, with **Stop using it**, and the server reads the amount from the finding itself.

## Charge review

A submitted charge is compared with the fee schedule amount before any cap, after the reductions CMS makes to that amount, such as for an ambulance trip shared with other patients: below, equal, above, or not compared, with the reason. On a claim that is not assigned, a charge above the limiting charge, the most a provider who does not participate may charge, is shown with that limit. A line without a charge is priced as if the charge were at least that amount. A charge of zero is flagged and not used. The difference is the charge less the fee schedule amount, with + or −. It is marked where the charge is below what Medicare would allow, or above the limiting charge; a charge above the fee schedule amount is ordinary. The review never says a claim was paid wrongly.

## Checks

Each estimate lists the checks that apply to it as checked, partly checked or skipped, with reasons. What could change an amount is repeated in the attention list at the top, with a next step if there is one. [Rule coverage](reference/rule-coverage.md) lists what this version can check at all.

A check's **Found** column lists what it matched, each with the source row. When a National Correct Coding Initiative (NCCI) edit denies a line, the line's allowed amount, Medicare payment and patient responsibility are $0, labeled with the edit, its row and the fact that the patient cannot be billed; the line leaves the encounter's other reductions, and the attention list and charge review name it. What each edit checks, and what it cannot, is in [coding edits](payment-systems/coding-edits.md).

## What Medicare does not pay

Where a payment status means Medicare does not pay, the Medicare payment is a known $0 and patient responsibility is unavailable: nothing establishes what the provider may charge. If CMS publishes an amount for reference, it appears apart, and never in a total or comparison.

CMS's coverage indicator for a code, quoted from the Healthcare Common Procedure Coding System (HCPCS) file with its release, effective dates and row, is shown under the code in the worksheet, on the line in the result, in **Copy calculation** and in the exported CSV. It is general CMS reference information, not a coverage decision for any patient, and it changes no amount. When it marks a code as not covered, a critical **Not covered** status sits beside it, in the worksheet and just above the line's amounts, or under **Estimate unavailable** when the code has none, and the attention list says so. When CMS publishes none, the line says _No CMS coverage indicator is published for this code._

## Related

- [AI features](ai-features.md)
- [Known limitations](known-limitations.md)
- [Pricing engine](specification/pricing-engine.md)
- [Reason codes](reference/reason-codes.md)
- [Rule coverage](reference/rule-coverage.md)
