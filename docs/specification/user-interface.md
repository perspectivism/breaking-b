# User interface

Visual direction, wireframes for every screen at desktop and phone widths, and interaction flows.

Abbreviations: artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), comma-separated values (CSV), Current Procedural Terminology (CPT), electronic data interchange (EDI), Model Context Protocol (MCP), Web Content Accessibility Guidelines (WCAG).

## Contents

- [Visual direction](#visual-direction)
- [Screens](#screens)
- [Search and worksheet](#search-and-worksheet)
- [Results](#results)
- [Ask and web lookup](#ask-and-web-lookup)
- [Upload and job](#upload-and-job)
- [Medicare data](#medicare-data)
- [Glossary and About](#glossary-and-about)
- [First-run setup](#first-run-setup)
- [Administration](#administration)
- [Flows](#flows)
- [Entry points](#entry-points)
- [Related](#related)

## Visual direction

Clear cards on a quiet ground, aligned figures, one accent and one main button on each screen. Amounts lead; color always means something. B7 checks every pair of colors for WCAG 2.2 AA contrast in both themes and may adjust a value to pass.

| Token | Light | Dark |
| --- | --- | --- |
| Background, surface | `#eef2f4`, `#ffffff` | `#0d1418`, `#162026` |
| Text, secondary text | `#10212a`, `#4c5e68` | `#eaf1f4`, `#a3b4bd` |
| Line | `#d9e2e6` | `#2a3840` |
| Accent (links, focus, main buttons) | `#0b5c7a` | `#6cc5e6` |
| Claim panel | `#0e5b79` to `#0a3a4e` | the same |
| Button hover, pressed | `#e2f1f6`, `#c9e2ec` | `#173340`, `#2c5068` |
| Primary button hover, pressed | `#084a63`, `#05384c` | `#8fd4ed`, `#b0e2f4` |
| Good | `#17633a` | `#7ed3a0` |
| Info | `#2456a6` | `#8fb8f5` |
| Caution | `#7a4d00` | `#f0bd5c` |
| Critical | `#a3222c` | `#ff9a9f` |

_Neutral_ uses text color and _muted_ secondary text.

| Token | Value |
| --- | --- |
| Type | System sans-serif; tabular figures for amounts; system monospace for math |
| Sizes | 14, 16 (body), 20, 30, 40 px (lead amounts) |
| Spacing | 4, 8, 12, 16, 24, 32, 48 px |
| Corners | 10 px controls, 16 px cards, 20 px claim panel |
| Elevation | Cards just above the page; popovers and dialogs over it |
| Motion | [Design values](non-functional-requirements.md#design-values) |
| Widths | Phone below 640 px, tablet to 1023, desktop from 1024, with the claim panel beside the lines from 1056; text column at most 1200 |
| Cursor | Hand on whatever one click acts on: buttons, links, checkboxes and radio buttons with their labels, dropdowns, expandable rows, suggestion lists, file choosers; "not allowed" while disabled; help on glossary terms |
| Buttons | Hover tints the button and edges it in the accent; pressing deepens the tint and nudges it down 1 px; links and glossary terms keep their own look |
| Number fields | A phone shows the keypad for it. A key that can never be right, such as a letter or a second decimal point, does nothing. A paste loses its currency sign, thousands separators, percent sign and outer spaces; anything else wrong in it stays and is reported, never dropped |
| Field errors | Never while a field is first typed in: checked when it is left or its form is sent, then again on each keystroke until right. Sending shows every error and focuses the first; buttons stay enabled, except those that wait for consent: a license's accept, until every statement is ticked, and Remove all CPT content, until its confirmation is typed. Labels state ranges; the browser applies the server's rules with its messages, and the server checks again |

**Status**, always icon plus word:

| Status | Icon | Examples |
| --- | --- | --- |
| Neutral | none or check | Priced, Checked |
| Good | check | Matches estimate |
| Info | i | Priced with earlier rates, Default used |
| Caution | triangle | Before edits, Needs review, Potential overpayment |
| Critical | octagon | Not covered, Invalid, Denied, Potential underpayment |
| Muted | dash | Unavailable, Skipped, Not compared |

**Source badges** (EXP-09), a word in a bordered label, never color alone:

| Source                  | Badge                                           |
| ----------------------- | ----------------------------------------------- |
| CMS dataset or document | Solid border, accent: "CMS" and the release     |
| Medicare contractor     | Solid border, text color: the contractor's name |
| Web lookup, verified    | Double border, info: "Web, verified"            |
| Web lookup, unverified  | Dashed border, caution: "Web, unverified"       |
| Supplied by the user    | Dotted border, text color: "Your rate"          |
| Edited before pricing   | Dotted border, info: "Edited"                   |

**Shortcuts:** `/` search, `Ctrl` or `Cmd`+`Enter` price, `?` help panel with the shortcuts and legend the current screen uses; on the worksheet it starts with the four steps of pricing.

**Feedback:** an action says what it did beside the button that started it, in a status line screen readers announce, with a progress bar while a load runs. A person who took an action is named as "you" or "another person"; the audit log keeps the account ID.

## Screens

| Screen | Path | Role |
| --- | --- | --- |
| Worksheet, with search and results | `/` | User |
| Job list and job | `/jobs`, `/jobs/<id>` | User |
| Medicare data | `/data` | User |
| Connect an AI assistant | `/connect-ai` | User |
| Glossary, About | `/glossary`, `/about` | User |
| Lookup confirmation (from MCP) | `/approve/<id>` | User |
| First-run setup | `/setup` | Admin |
| Admin: status, releases, mappings, CPT content, settings, roles, audit | `/admin/...` | Admin |
| Style guide | `/style-guide` | Development builds |

Every screen has the same header (name; the screens the account can open, Worksheet, Bulk jobs, Medicare data, AI assistants and Administration, with the current one on a tint; the theme button; Help; Sign out) and footer (About, Glossary, version, and "Estimates only, not Medicare payments. Provided as is, without warranty; use at your own risk."). Code search is on the worksheet, above the lines it adds to. Empty, loading and error states are designed: an empty worksheet points to the search above it; loading shows placeholders of the final size; an error says what happened and what to do.

## Search and worksheet

Desktop:

```text
+------------------------------------------------------------------------------+
| Breaking B                                          [Theme]  Help  Sign out  |
| Worksheet  Bulk jobs  Medicare data  AI assistants  Administration           |
+------------------------------------------------------------------------------+
| Price a claim                                      [Import CSV] [Paste rows] |
| +--------------------------------------------------+ +---------------------+ |
| | ZIP [    ] Place of service [v] Deductible [v]   | | Estimated total     | |
| | <state, locality, contractor>                    | | $<amount>           | |
| | > Display options                                | | Medicare pays <amt> | |
| +--------------------------------------------------+ | Patient pays  <amt> | |
| [ Search for a code or a service                   ] | [  Price claim  ]   | |
| +--------------------------------------------------+ | Changes pending     | |
| | Line 1                    Medicare rate   [copy] | | [  + New claim  ]   | |
| | <description>             $<amount>       [bin]  | | <what to do ...>    | |
| | Code   Modifiers  Date         Units  Charge     | +---------------------+ |
| | E0143  [NU x] +   2026-11-03   1      [      ]   |   stays in view         |
| | > About this code                                |                         |
| +--------------------------------------------------+                         |
| [Add a line]                                                                 |
+------------------------------------------------------------------------------+
```

Phone:

```text
+----------------------------+
| Breaking B          [menu] |
| ZIP code [      ]          |
| Place of service [      v] |
| Part B deductible [     v] |
| [ Search code or service ] |
| +------------------------+ |
| | Line 1    [copy] [bin] | |
| | <description>          | |
| | Medicare rate $<amt>   | |
| | Code [    ] Mods [   ] | |
| | Date [    ] Units [  ] | |
| | Charge [  ]            | |
| +------------------------+ |
| [Add a line]               |
| +------------------------+ |
| | Estimated total        | |
| | $<amt>   [Price claim] | |
| +------------------------+ |
+----------------------------+
```

**New claim** is under **Price claim** in the panel, or on a phone in the top row. After pricing the page rests at the estimate, so **Start a new claim** stands beside its heading, too. A press keeps the office's ZIP code and place of service, clears the rest and leaves **Undo** beside it. The empty claim's text links to what it names: the search box, **Import CSV** and **Paste rows**.

Every screen says under its title what it is for and when to come to it; Administration says so once above its tabs, too.

Edited fields show **Changed**, new lines **Added**, and a removed line leaves the table. **Add a line** is the only button under the lines: a line or value is entered again rather than undone. With every line removed, no estimate shows. Settings no line needs are hidden; physician lines add setting, participation, practitioner type and qualifying participant status. A **Same session?** choice appears only when a session rule applies. Place-of-service codes appear beside their plain names.

Paste rows and Import CSV first show what the rows should look like, both widths (Import CSV has **Choose CSV file** in place of the text box):

```text
+-- Paste rows ------------------------------------------+
| Rows copied from a spreadsheet, with the column names  |
| in the first row                                       |
| [                                                    ] |
| The first row names the columns. Then add one row ...  |
| | code  | modifiers | units | date of service | ...  | |
| | E0143 | NU        | 1     | 11/3/2026       | ...  | |
| - Each row needs a code. The rest can be empty.        |
| - <what empty cells, two modifiers and others mean>    |
| [Download this example]                                |
|                          [Cancel] [Add 0 of 0 lines]   |
+--------------------------------------------------------+
```

Then the preview (the table scrolls in its own box on a phone):

```text
+-- Paste rows ------------------------------------------+
| Row | A code | B modifier | C units | D date     |     |
| 1   | E0143  | NU         | 1       | 2026-11-03 | ok  |
| 2   | E01    |            | 1       | 2026-11-03 | ! A |
| Kept: code, modifier, units, date. Dropped: 2 columns  |
|                          [Cancel] [Add 1 of 2 lines]   |
+--------------------------------------------------------+
```

ZIP code not found:

```text
+-- We couldn't find <ZIP> ------------------------------+
| It looks valid, but isn't in CMS's file. New ZIP codes |
| can be missing.                                        |
| ( ) Choose state and county  [State v] [County v]      |
| ( ) Use a nearby ZIP: <ZIP> (locality <name>)          |
|     The result will say it uses a substitute location. |
|                                   [Cancel] [Use this]  |
+--------------------------------------------------------+
```

## Results

Desktop, below the worksheet:

```text
+------------------------------------------------------------------------------+
| ! Changes pending - amounts below are the Last priced estimate     [Reprice] |
+------------------------------------------------------------------------------+
| Estimated total                                       Medicare pays    <amt> |
| $<amount>                                             Federal cut      <amt> |
| What Medicare allows for this claim, from 2 fee ...   Patient pays     <amt> |
+------------------------------------------------------------------------------+
  Breakdown by fee schedule
+------------------------------------------------------------------------------+
| Equipment                                                                    |
| +--------------------------------------------------------------------------+ |
| | Part B deductible not entered. Medicare starts paying only after the     | |
| | patient's yearly deductible is met ...            [Enter the deductible] | |
| +--------------------------------------------------------------------------+ |
| Allowed amount  Estimated Medicare payment    Estimated patient              |
|                                               responsibility                 |
| $<amount>       If the deductible is met <$>  If the deductible is met <$>   |
|                 If none of it is paid    <$>  If none of it is paid    <$>   |
| 2 of 2 lines    2 of 2 lines                  2 of 2 lines                   |
| Who pays the allowed amount                                                  |
| If the deductible is met          [ Medicare pays | reduction | patient ]    |
| If none of the deductible is paid [ patient pays                        ]    |
| Federal cut: the across-the-board cut (sequestration) ...                    |
| Calculated for 2026-11-03 - Priced for the location entered                  |
+--------------------------------------+---------------------------------------+
| Attention                            | Line 1  E0143                         |
| ^ Unit limits not checked: affects   | Fee schedule $<amount>   CMS DME26-D  |
|   the allowed amount. <why>          | Allowed      $<amount>                |
|                                      | [Show the math] [Copy calculation]    |
|                                      | Charge review: below fee schedule     |
+--------------------------------------+---------------------------------------+
| Checks v   Charge review v   Compare dates v   Documents v                   |
| Original Medicare Part B estimate, not a payment decision. ...               |
+------------------------------------------------------------------------------+
```

After the claim's total and who pays it, each number appears once. When the breakdown is drawn, its amounts are the Medicare and patient totals, so the totals show only the allowed amount; a payment system with one line does not repeat the totals on that line; a math step shows its formula with names, then once with the numbers, each number that has a source opening it under its equation. Amounts are grouped by payment system, each with its own totals; a setting or participation default shows only where the system uses it. When a line is missing an amount, the others' sum stands where its total was, marked Subtotal with "1 of 2 lines", and that bar is not drawn. A line with no estimate is named once, above the payment systems, with **Why line N has no estimate**.

The math, opened, with the source of one number shown:

```text
+-- The math ------------------------------------------------------------------+
| Based on  Hospital <CCN> <name>   APC <n>                                    |
| The amount Medicare allows                                                   |
|   Wage-adjusted rate    <rate> x 60% x [<index>] + <rate> x 40%  = <amt>     |
|                         rate x labor share x wage index + ...                |
|   | Hospital wage index <index>                                              |
|   | <release>, effective <dates>. Field "<name>" (column F), row <n>         |
|   | of <file>                                                                |
|   | Open the file at its publisher   > File details and archived copy        |
| If the deductible is met, the patient pays <amt> and Medicare pays <amt>     |
|   Coinsurance           <amt> x 20%                              = <amt>     |
| [Show every step (22)]                                                       |
| > Rows used from Medicare's files (3)                                        |
+------------------------------------------------------------------------------+
```

A number with a source is underlined with dots; pressing it opens the source, and again closes it. An open calculation takes the width of the page, also where payment systems sit side by side.

A physician's service with no place of service and no clinician status entered:

```text
+-- Which one applies? --------------------------------------------------------+
| What Medicare pays depends on this. Choose an answer to see only the ...     |
| Where was the service given?  [Office or home (11, 12)]                      |
| [Facility, such as a hospital]                                               |
|                               [(x) Not sure: show both]                      |
| Is the clinician a qualifying participant (QP) ...?                          |
|                               [No] [Yes] [(x) Not sure: show both]           |
+------------------------------------------------------------------------------+
v Physician fee schedule  Office rate, other clinician              <amt>
> Physician fee schedule  Office rate, qualifying APM participant   <amt>
> Physician fee schedule  Facility rate, other clinician            <amt>
```

Phone:

```text
+----------------------------+
| Equipment                  |
| Allowed amount             |
| $<amount>     2 of 2 lines |
| Estimated Medicare payment |
| $<amount>     2 of 2 lines |
| Estimated patient          |
| responsibility             |
| $<amount>     2 of 2 lines |
| Deductible (Met)(Not met)  |
| [Medicare |red.| patient ] |
| ! Attention (2)          v |
| Line 1 E0143             v |
| Show the math            v |
|  1 Fee schedule amount     |
|    <amt>  source >         |
| Checks v  Compare dates v  |
+----------------------------+
```

Estimate unavailable, both widths:

```text
+-- - Estimate unavailable ------------------------------+
| <reason from the catalog>                              |
| Available pricing dates: <ranges>                      |
| [Load data and reprice]                                |
| Loads all <n> Medicare releases this line's payment    |
| rules read for its date, in one step.                  |
| [Estimate with earlier rates (<date>)]                 |
| [Choose another date]                                  |
+--------------------------------------------------------+
+-- Ask about this price --------------------------------+
| Ask questions to learn more about this result, such    |
| as why a line could or couldn't be priced.             |
| Your question is sent to AI as typed, with the claim's |
| codes and amounts, so leave out patient details.       |
| (Why couldn't this be priced?) (What would it take to  |
|  price it?)                                            |
| [ Ask a question                              ] [Ask]  |
+--------------------------------------------------------+
```

Reference amounts and price references sit under their line as "Reference only, excluded from Medicare totals".

When the setting is unknown (R2), facility and non-facility estimates that differ are columns on desktop and tabs on a phone.

Compare dates, desktop:

```text
+-- Compare dates -------------------------------------------------------------+
| (Two dates) (Date range)   From [2026-01-01]  To [2026-11-03]      [Compare] |
|            2026-01-01    2026-11-03    Difference    Change                  |
| <code> line 1  $<amount>  $<amount>    +$<amount>    +<n>%                   |
| What changed                                                                 |
| <code> line 1: <release> replaced <release>: <field> <old> to <new>          |
|   $ |        ________                                                        |
|     | ______|        |  (gap: <reason>)   ________                           |
|     +---------------------------------------------------  date               |
| From       | To         | Allowed   | Release                                |
| 2026-01-01 | <date>     | $<amount> | <release>                              |
+------------------------------------------------------------------------------+
```

The two-date view shows the first table; a date range adds the step chart and its table. Phone:

```text
+----------------------------+
| Compare dates              |
| (Two dates) (Date range)   |
| From [2026-01-01]          |
| To   [2026-11-03]          |
| [        Compare         ] |
| <code> line 1              |
| 2026-01-01   $<amount>     |
| 2026-11-03   $<amount>     |
| Difference   +$<amount>    |
| Change       +<n>%         |
| What changed: <text>       |
| [ step chart, full width ] |
| <dates>  $<amount>         |
+----------------------------+
```

## Ask and web lookup

```text
+-- Ask about this price --------------------------------+
| Ask questions to learn more about this result, such    |
| as why a line could or couldn't be priced.             |
| Your question is sent to AI as typed, with the claim's |
| codes and amounts, so leave out patient details.       |
| (Why this payment system?) (What changed since last    |
|  year?)                                                |
| [ Ask a question                                     ] |
| [Ask]                                                  |
| General questions: What is the allowed amount? ...     |
| +----------------------------------------------------+ |
| | <the question>                                     | |
| | AI answer                                          | |
| | <sentence> [1]                                     | |
| | Interpretation: <sentence>                         | |
| | <code> <description>              [Add to claim]   | |
| | Sources                                            | |
| | 1. Claims Processing Manual, chapter 20, page 30   | |
| +----------------------------------------------------+ |
+--------------------------------------------------------+

+-- Will be sent to Foundry -----------------------------+
| [x] Line 2: rate                                       |
|     Code <code>, locality <name>, year 2026            |
| [ ] Line 3: description                                |
| Foundry may search the web using these details.        |
| Search by <backend>. Terms                             |
| Request limit 20. Spending threshold 60 (soft)         |
|                              [Cancel] [Look up 1 item] |
+--------------------------------------------------------+

+-- Found for line 2 ------------------------------------+
| Published rate from web lookup  $<amount>   Verified   |
| <publisher>, retrieved <date>   [Open source]          |
| [ ] Use this rate                                      |
+--------------------------------------------------------+
```

The same single column fits a phone; panels open full-width. While the answer is worked out, its card is already there: light moves around its edge and over three empty lines, and it says "Reading your estimate and CMS documents…". For people who turn motion off, it stands still. For uploaded data only the general questions appear, with no text box. A lookup an agent requested opens the same preview at `/approve/<id>`.

## Upload and job

Desktop:

```text
+------------------------------------------------------------------------------+
| Bulk jobs                                                                    |
| +- Estimate what Medicare should ----+ +- Check what Medicare paid --------+ |
| |  pay                               | | <when to use it, what it shows>   | |
| | <what you get>                     | | 1. The claims you sent (837)      | |
| | > See an example CSV file          | |    <file>  Remove                 | |
| | [ ] Use earlier rates when ...     | |    [Add another claim file]       | |
| |     <what on and off do>           | | 2. What Medicare paid (835)       | |
| | [Choose claim file]                | |    [Add payment file]             | |
| |  or drop it here                   | | 3. Clinicians qualifying APM ..?  | |
| |                                    | |    [Not known v] <CMS's lookup>   | |
| |                                    | | [Compare payments]                | |
| |                                    | |  or drop all the files here       | |
| +------------------------------------+ +-----------------------------------+ |
| Your jobs     <each deleted when it expires>                                 |
+------------------------------------------------------------------------------+
| Job <id>   complete   expires in 23 h   [Download v] [Delete job]            |
| Lines read 400                                  Claims flagged 12            |
| Priced               ################### 372    <- select a bar to filter    |
| Denied               # 8                                                     |
| Estimate unavailable # 20                                                    |
| Flagged claims: <fix in the worksheet>   Skipped claims: <correct the file>  |
| Totals: Equipment, 2026-11  $<amount>  Incomplete: 20 lines excluded         |
| Claim | Line | Code  | Allowed   | Medicare  | Patient   | Status            |
| 17    | 1    | E0143 |           |           |           | ! Not valid: <xx> |
| 18    | 1    | E0143 | $<amount> | $<amount> | $<amount> | Priced  [Open]    |
|                                                         < 1 2 3 ... >        |
+------------------------------------------------------------------------------+
```

Counts are illustrative. Reviewing, and running:

```text
+------------------------------------------------------------------------------+
| Job <id>   review      12 claims flagged of 190                [ Price all ] |
| Claim | Line | Problem                                 |                     |
| 17    | 1    | ! Modifier <xx> is not valid on <date>  | [Edit as worksheet] |
| 23    |      | ! Skipped: no date of service           | position <n>        |
+------------------------------------------------------------------------------+
| Job <id>   running     Read 400   Priced 120   Flagged 12       [Delete job] |
| [############----------------------------]                                   |
+------------------------------------------------------------------------------+
```

```text
+----------------------------+   +----------------------------+
| Job <id>       review      |   | Job <id>       running     |
| 12 of 190 claims flagged   |   | [######--------------]     |
| [       Price all        ] |   | Read 400  Priced 120       |
| Claim 17 line 1            |   | Flagged 12                 |
|  ! Modifier not valid      |   | [Delete job]               |
|  [Edit as worksheet]       |   +----------------------------+
+----------------------------+
```

The finished job on a phone:

```text
+----------------------------+
| Jobs                       |
| [ Choose claim file ]      |
| Job <id>      complete     |
| Lines read 400             |
| priced 380  unavailable 20 |
| Claims flagged 12          |
| [Download v] [Delete job]  |
| Claim 17 line 1            |
|  E0143  ! Invalid modifier |
|  [Open]                    |
| Claim 18 line 1            |
|  E0143  Allowed $<amount>  |
+----------------------------+
```

Reconciliation (R4), from **Check what Medicare paid**, where it comes before the estimates, or **Attach 835** on an 837 job's page; a result's box or a code to check filters the table, and the lines with the most money to check come first, 10 to a page:

```text
+------------------------------------------------------------------------------+
| Payment reconciliation                                                       |
| #############################|####|##|///|---                                |
| [Matches ] [Potential    ] [Potential   ] [Denied   ] [Not compared]         |
| [90%     ] [underpayment ] [overpayment ] [2 lines  ] [3 lines     ]         |
| [90 of 97] [$<amount>    ] [$<amount>   ] [$<billed>] [Needs review]         |
| Codes to check                                                               |
| Code     | Potential underpayment | Potential overpayment | Denied           |
| <code>   | $<amount> on 3 lines   | -                     | $<amount>        |
| [Show all 8 codes]                                                           |
| Lines                                                                        |
| Claim    | Code   | Billed | Estimated | Medicare | Differ- | Result         |
|          |        |        | payment   | paid     | ence    |                |
| <number> | <code> | $<amt> | $<amount> | $<amt>   | -$<amt> | ! Potential    |
| <date>   |        |        | Show the  |          |         | underpayment:  |
|          |        |        | math      |          |         | <why>          |
| [Previous page]  1 to 10 of 100  [Next page]                                 |
| > 1 835 file, 1 provider-level adjustment                                    |
| > Compare with the rates of an earlier day                                   |
+------------------------------------------------------------------------------+
```

```text
+----------------------------+
| Payment reconciliation     |
| Matches estimate 90%       |
| Potential underpayment     |
|  $<amount>                 |
| Denied 2 lines             |
| Codes to check             |
| <code>                     |
|  Potential underpayment    |
|   $<amount> on 3 lines     |
| [Show all 8 codes]         |
| Claim <number>  <date>     |
|  Estimated payment $<amt>  |
|   Show the math            |
|  Medicare paid $<amount>   |
|  Difference -$<amount>     |
|  Potential underpayment    |
|   <why>                    |
|  Adjustments <codes>       |
| [Next page] 1 to 10 of 100 |
+----------------------------+
```

## Medicare data

```text
+------------------------------------------------------------------------------+
| Load a year of rates                    Year [2026 v] [Load all 2026 rates]  |
| Equipment         Loaded for dates of service: <dates>  > 2026 files: 3 of 4 |
| Release  | Effective | Published | Status                         |          |
| DME26-D  | <dates>   | <date>    | Ready to price                 |          |
| DME26-C  | <dates>   | <date>    | Available to load              | [Load]   |
| <name>   | <dates>   | <date>    | ! Needs Admin review: <reason> |          |
+------------------------------------------------------------------------------+
```

```text
+----------------------------+
| Medicare data  [2026 v]    |
| [Load all 2026 rates]      |
| Equipment   <dates>        |
|  DME26-D  Ready to price   |
|  DME26-C  Available [Load] |
+----------------------------+
```

## Glossary and About

```text
+-- Glossary ----------------------+   +-- popover -----------------+
| [ Find a term ]                  |   | GPCI                       |
| GPCI  Geographic Practice Cost   |   | Geographic Practice Cost   |
|       Index. <sentence>          |   | Index. <sentence>          |
|       <longer text>  CMS source  |   | CMS source   Full entry    |
+----------------------------------+   +----------------------------+

+-- About -------------------------------------------+
| Breaking B <version>    Source: commit <sha>       |
| <copyright notice>  Provided as is, no warranty    |
| License   CPT licensing notice                     |
| Results are estimates, not adjudicated payments.   |
+----------------------------------------------------+

+-- Footer, every screen --------------------------------------------+
| Medicare data  About  Glossary  ...           Version <version>    |
| Estimates only, not Medicare payments. Provided as is, without     |
| warranty; use at your own risk.                                    |
+--------------------------------------------------------------------+
```

Both are one column, so phones show the same. A build without a release commit shows its version with "(local build)". Until setup is finished the footer links only About, which opens over the setup screen and keeps its choices.

## First-run setup

It opens on one page with one main button (ADM-10):

```text
+------------------------------------------------------------------------------+
| Start pricing in one click                                                   |
| Accept the licenses below and Breaking B does the rest: it loads             |
| Medicare's <year> prices and opens your first claim.                         |
| +--------------------------------------------------------------------------+ |
| | <license>   Covers: <what>. Licensor: <who>.                             | |
| | > Read the license and what you confirm                                  | |
| | ...                                                                      | |
| +--------------------------------------------------------------------------+ |
| [                     Accept all and start pricing                         ] |
| Choosing this accepts every license above and confirms its statements.       |
| - <where CPT codes then show>                                                |
| - <which AI can receive them>                                                |
| - <that Medicare's own payment lists are used>                               |
| To decide each of these yourself, choose licenses and settings. You can      |
| also change them later under Administration.                                 |
| Loading 2026 prices, then 2025                       About <n> minutes left  |
| [=========>                    ]                                             |
| Downloading or Saving to the database: <set of files>                   <n>% |
| <that you can start right away>                                              |
+------------------------------------------------------------------------------+
```

The button waits until every license's text has been read, which comes before any file. In the browser that finished setup, the same bar then stands above every screen until the load ends, with one line more, which opens to what can be priced now and what is available soon, the soonest first (ENG-14):

```text
+------------------------------------------------------------------------------+
| Loading 2026 prices, then 2025                       About <n> minutes left  |
| [=========>                    ]                                             |
| Downloading or Saving to the database: <set of files>                   <n>% |
| > <n> of <n> Medicare price lists are ready to use.                          |
+------------------------------------------------------------------------------+
```

The bar keeps its height while this year loads, whatever it says. A price list whose rates are in while rules that some of its claims need still load is listed apart from those that can be priced. Once this year is in, the same bar goes on for the year before, and says so:

```text
+------------------------------------------------------------------------------+
| 2026 prices are ready. Now loading 2025                                      |
| [======>                       ]                                             |
| Downloading and saving Medicare's 2025 files                            <n>% |
| You can price 2026 claims now. <why 2025 loads, and what it covers>          |
+------------------------------------------------------------------------------+
```

If a service cannot be priced once the load has ended, the heading counts those that can, and a line for each reason accounts for the others: those that need a license, wait on a held file or are paused, each with a link to what an Admin must do; those that could not be loaded or checked, which are tried again every hour, with a link to where the reason is; and those being saved or not published yet, for which nothing needs doing. On the setup page the next step of setup comes first. **Which ones, and why** is folded under it. The message updates automatically. The bar stays while anything is still on its way; once nothing is, **Dismiss** takes the corner where the time left stood. If a license's text changes while setup is open, **Finish setup** and the main button refuse, show the new text and clear a tick given to the old one.

**Choose licenses and settings** takes two steps, each numbered in a circle; a done step shows a check, and the current one is filled:

```text
+------------------------------------------------------------------------------+
| (1) Licenses - (2) Options                                                   |
| 1 Licenses  [ ] Accept all <n> licenses                                      |
|             <license>  > Read the license   [ ] I accept: <license>          |
|             Accepting it confirms: <statements>                              |
| 2 Options   <the defaults, in a list>                                        |
|             > Change defaults  (CPT codes, Medicare data, notifications, AI) |
|                                           [Back] [Next] or [Finish setup]    |
+------------------------------------------------------------------------------+
```

## Administration

Desktop, with the mapping screen open:

```text
+----------+-------------------------------------------------------------------+
| Status   | Held: Part B drugs, January 2027      since <date>                |
| Releases | Failed: column "<new>" not recognized                             |
| Mappings | Was                  | Now                  |                     |
| CPT      | <column>   money     | <column>   money     | same                |
| Settings | <old name> text      | <new name> text      | ! renamed?          |
| Roles    |                      | <column>   text      | ! new               |
| Audit    | Fix: [Mapping pack <v>] [Foundry proposal] [Edit mapping]         |
|          | [Validate in staging]                  [Reject]  [Approve]        |
+----------+-------------------------------------------------------------------+
```

| Screen | Content | Actions |
| --- | --- | --- |
| Status | What waits for an Admin, dataset versions, available pricing dates, last and next check, AI state, how to connect a program (REST API) or an AI assistant and open Grafana, job queue | Check for new files now, copy an address |
| Releases | Each release, its state, its checks and, when more changed than usual, its biggest changes with a link to the publisher's page; a copy a newer one replaced, with the day | Approve, reject (confirmed), dismiss a note about large changes, roll back (confirmed), import a file |
| Mappings | Held releases and layout diffs | Apply, edit, validate, approve, export |
| CPT content | Mode, attestations, channels, payment modifiers | Change, upload, confirm modifiers, remove all |
| Settings | A row each for data updates, bulk jobs, AI features, and export and import, showing what is saved and whether a change is not | One **Save changes** for every section, export, import |
| Roles | Who has which role, read-only | Open in Entra |
| Audit | What was done, by whom, when, and each value as it was and is now, in words; the full record on request | Filter |
| Sources | Changes that wait for a decision, then a row for each dataset, by title, those whose pages cannot be read first and open | Search, move pages, edit the definition |

The menu groups the screens: Overview, Medicare data, Licenses and System. The long screens (Status, Releases, Sources, Licenses, CPT content and Settings) are rows (`>`), each showing its answer and any problem while closed. What needs an Admin is in view or open: a license not accepted, a source whose pages cannot be read, the first release on hold or much changed, and any setting to fix. Opening one closes no other. A release acted on stays in its place, with what became of it, until the filter changes. Rules without a list, most of the payment modifiers at first, are folded under those with one.

Leaving Settings, Sources, CPT content or a bulk job's review with a change that is typed and not saved asks first, by a link, Back, **Sign out** or closing the tab, naming what would be dropped; staying is the first choice, and a save that lands meanwhile answers it. In a review, **Price all** and **Edit claim** on another claim ask too, each saying what it would do. Where a page keeps itself up to date (Status and Releases), a reading that fails keeps what is shown, says so along the bottom of the window and is tried again every few seconds.

Each opens in the same frame as Mappings, beside the menu:

```text
+-- Status --------------------------------------------------------------------+
| Needs attention                                                              |
| ! 1 release held   [Open Releases]                                           |
| New files from Medicare                                                      |
| Checked <time>. <n> new files are in use.      [Check for new files now]     |
| v What you can price    <n> of <n> Medicare price lists have prices today.   |
|   | Payment system | Dates of service        | Needs               |         |
|   | Equipment      | <dates>, gap <dates>    | <datasets>          |         |
| > Medicare files        ! 1 on hold. <n> of <n> sets of files are in use.    |
| > AI                    On; web lookup off.                                  |
| > Tools and addresses   REST API, AI assistants, Grafana and the database.   |
| > Bulk jobs and Admin role  <jobs waiting and running>; <who holds it>       |
+------------------------------------------------------------------------------+

+-- Releases ------------------------------------------------------------------+
| Show [Held | Published | In use, changed more than usual | All v]            |
| Release | State     | Rows   | Amounts changed |                             |
| <name>  | staged    | <n>    | <n>, most <n> % | [Approve] [Reject]          |
| <name>  | published | <biggest changes>  | [Dismiss this note] [Roll back]   |
| <name>  | published | <n>    |                 | [Roll back]                 |
| <name>  | awaiting acceptance: license text    | [Read and accept]           |
+------------------------------------------------------------------------------+

+-- CPT content ---------------------------------------------------------------+
| > License                <mode>. Accepted by <name> on <date>                |
| > Where CPT codes show   Showing now: Web app, REST API.                     |
| > AI use of CPT content  Allowed for 1 of 2 AI uses.                         |
| v Payment modifiers and code lists   ! 2 lists wait for you                  |
| Medicare changed 2 lists since you saved them ...                            |
| [Use Medicare's 2 lists and save]                                            |
| Copies the codes and modifiers from Medicare's documents ... and saves them  |
| Rule           | Medicare's list             | List pricing uses | Status    |
| <rule>         | <list>                      | [               ] | Medicare  |
|                | Added <..>  Removed <..>    | [Use Medicare's   | changed   |
|                | You confirmed <revision>    |  list]            | its list  |
|                | Read it in <document, page> |                   |           |
|                                                            [Save the lists]  |
| > Uploaded descriptions  Editions <year>, <year>.                            |
| > Remove all CPT content Deletes everything from CPT here ...                |
+------------------------------------------------------------------------------+

+-- Settings ------------------------------------------------------------------+
| > Data updates           Checks Medicare every 24 hours. Earlier years: ...  |
| v Bulk jobs              Kept for 24 hours, with their results.              |
|   Keep bulk jobs and their results, in hours (1 to 720) [24]                 |
| > AI features            Off. Pricing and search work without them.          |
| > Export and import      Copies the settings to a file, or takes them ...    |
| [Save changes]  Not saved yet                                                |
+------------------------------------------------------------------------------+

+-- Roles ---------------------------------------------------------------------+
| Name       | Role  | Assigned as |                                           |
| <name>     | Admin | user        |                  [Change in Entra]        |
+------------------------------------------------------------------------------+

+-- Audit ---------------------------------------------------------------------+
| From [date] To [date]  Who [any v]  What [any v]                             |
| <time> | <object id> | <setting> | <old> -> <new>                            |
+------------------------------------------------------------------------------+
```

On a tablet the menu collapses. On a phone it becomes a list, each table row becomes a card, and only the layout diff scrolls sideways, inside its box:

```text
+----------------------------+   +----------------------------+
| Admin: Mappings          v |   | Admin: Releases          v |
| Held: Part B drugs         |   | <name>            staged   |
| ! column "<new>" unknown   |   |  <n> rows, <n> changed     |
| [was | now   scrolls --> ] |   |  [Reject]       [Approve]  |
| [Edit mapping]             |   | <name>         published   |
| [Reject]       [Approve]   |   |  [Roll back]               |
+----------------------------+   +----------------------------+
+----------------------------+   +----------------------------+
| Admin: Status            v |   | Admin: CPT content       v |
| ! 1 release held  [Open]   |   | ( ) None ( ) Download      |
| Equipment  DME26-D         |   | ( ) Upload                 |
|  Prices <dates>            |   | Accepted <date> [Withdraw] |
| Jobs 0 queued, 1 running   |   | Serve in: [ ] Web ...      |
| AI available               |   | [Remove all CPT content]   |
+----------------------------+   +----------------------------+
+----------------------------+   +----------------------------+
| Admin: Settings          v |   | Admin: Audit             v |
| Section [Retention v]      |   | [Filter v]                 |
| Bulk jobs [24] hours       |   | <time> <object id>         |
| [Export] [Import]  [Save]  |   |  <setting>                 |
+----------------------------+   |  <old> -> <new>            |
| Admin: Roles             v |   +----------------------------+
| <name>  Admin              |
| [Change in Entra]          |
+----------------------------+
```

Removing CPT content asks the Admin to type a confirmation, because it cannot be undone. Roles, Audit, About and the style guide only display, so they need no flow; Status links to the others, and Settings is a form that saves or shows its errors.

## Flows

Pricing and repricing:

```mermaid
stateDiagram-v2
  [*] --> Empty
  Empty --> Editing : add a line
  Editing --> Pricing : Price
  Pricing --> Current : result
  Pricing --> Editing : cancel or error, draft kept
  Current --> Pending : any edit
  Pending --> Current : edited back to what was priced
  Pending --> Pricing : Reprice
  Editing --> Cleared : New claim
  Current --> Cleared : New claim
  Pending --> Cleared : New claim
  Cleared --> Editing : Undo, or add a line
  Cleared --> Current : Undo, when it was priced
  Cleared --> Pending : Undo, when edits were pending
```

From nothing to an answer:

```mermaid
flowchart TD
  s[Search] --> c{Found locally?}
  c -->|yes| l[Add line]
  c -->|no| w[Offer paid lookup, if enabled]
  l --> z{ZIP known?}
  z -->|not found| g[Ask to make sure the ZIP code is correct]
  z -->|yes| n[Ask only what the code needs]
  g --> n
  n --> p[Price]
  p --> r{Priced?}
  r -->|yes| a[Amounts and attention]
  r -->|no| x[Reason and next steps]
  a --> m[Math and evidence]
  a --> q[Ask about this price]
  x --> d[Load data, estimate with earlier rates, other date, lookup]
  d --> p
```

Uploading:

```mermaid
flowchart TD
  u[Choose or drop a file] --> v{Usable file?}
  v -->|no| rej[Rejected, saying why]
  v -->|yes| f[Review: flagged claims first]
  f -->|edit| f
  f -->|Price all| j[Queued, running, progress]
  j --> t[Summary and table]
  t --> o[Open a claim as a worksheet]
  t --> dl[Download]
  t --> del[Delete job]
  t --> r4[Attach 835, R4]
  p[Check what Medicare paid: 837 files and their 835, R4] --> q{Anything to correct?}
  q -->|yes| f
  q -->|no| j
```

Looking up what is missing:

```mermaid
flowchart TD
  m[A line lacks a code, description or rate] --> ld{Can official data be loaded for it?}
  ld -->|yes| load[Load data first]
  ld -->|no| up{Upload-marked?}
  up -->|yes| no[Not offered]
  up -->|no| pv[Preview: exactly what is sent]
  ag[An agent asks through MCP] --> link[Agent gets a link] --> si[Person signs in at /approve] --> pv
  pv -->|cancel or expired| stop[Nothing sent]
  pv -->|confirm, once| run[Lookup]
  run --> f{Outcome per field}
  f -->|found| show[Finding beside the line] --> use{Use this rate?}
  use -->|checked| sc[Separate estimate beside the default]
  use -->|no| ref[Stays a reference]
  f -->|no match, failed, limit| retry[Retry only what is missing, with a new approval] --> pv
```

Loading data, from the worksheet or the Medicare data page:

```mermaid
flowchart TD
  d[Date not covered, or Load selected] --> e{Allowed to load every release needed?}
  e -->|held or license| r[Needs Admin review, naming the release]
  e -->|not this person| h[Ask an Admin]
  e -->|yes| q[Loading, with its stage]
  q --> p{Everything needed published?}
  p -->|no| t[Partial: dates ready, and what is missing]
  p -->|yes| w{From a worksheet?}
  w -->|no| n[Notice: ready to price]
  w -->|inputs unchanged| auto[Repriced automatically]
  w -->|inputs changed| b[Data ready - Reprice]
```

Glossary:

```mermaid
flowchart LR
  u[Underlined term] -->|tap, click or focus| pop[Popover]
  pop -->|Escape or outside| u
  pop --> src[CMS source]
  pop --> page[Glossary page]
  page --> find[Search terms]
```

Setting up and fixing a release:

```mermaid
flowchart TD
  first[First sign-in] --> adm{Admin?}
  adm -->|no| wait[Told an Admin must finish setup]
  adm -->|yes| wiz[Wizard] --> ready[Application opens; data loads]
  ready --> held[Notice: a release is held]
  held --> diff[See what changed]
  diff --> fix[Pack, proposal or edit]
  fix --> val{Valid in staging?}
  val -->|no| diff
  val -->|yes| ap[Approve] --> pub[Published]
```

## Entry points

Screens here cover EP-01 to EP-06 and EP-17, and the person's side of EP-08 (lookup approval), EP-11 (findings) and EP-15 (mapping packs). EP-13 is Grafana's own interface. EP-07, EP-09, EP-10, EP-12, EP-14 and EP-16 have no screen.

## Related

- [User stories](user-stories.md)
- [API and MCP contracts](api.md#names)
- [Functional requirements](requirements.md#user-interface)
