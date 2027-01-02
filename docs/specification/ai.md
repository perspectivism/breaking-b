# Artificial intelligence

How Breaking B uses Microsoft Foundry: what is sent, what never is, and how output is checked. Artificial intelligence (AI) explains, searches and proposes; it has no tool that writes.

Abbreviations: Centers for Medicare & Medicaid Services (CMS), Code of Federal Regulations (CFR), Current Procedural Terminology (CPT), HyperText Markup Language (HTML), Hypertext Transfer Protocol Secure (HTTPS), mebibyte (MiB), Model Context Protocol (MCP), Portable Document Format (PDF), plain text file (TXT), protected health information (PHI), Representational State Transfer (REST), server-side request forgery (SSRF).

## Contents

- [Features](#features)
- [What is sent](#what-is-sent)
- [Model roles](#model-roles)
- [Asking about a price](#asking-about-a-price)
- [Web lookup](#web-lookup)
- [Usage limits](#usage-limits)
- [Safeguards](#safeguards)
- [When AI is unavailable](#when-ai-is-unavailable)
- [Local sign-in](#local-sign-in)
- [Entry points](#entry-points)
- [Related](#related)

## Features

| Feature | Input | Output | Who decides |
| --- | --- | --- | --- |
| Ask about this price | Question, the lines' codes and descriptions, trace, the result's reasons, labels and checks, CMS passages; the web search gets the question only | Cited answer, with codes from Breaking B's own search | The reader |
| General questions | None: the answers are written | Written answer with CMS links | The reader |
| Semantic search | Search text | Ranked codes, mixed with text matches | The user picks |
| Plain-language explanation | A code and its loaded description | Labeled text beside the original | The reader |
| Web lookup | Approved fields only | Findings, apart from prices | The user |
| Mapping proposal | Old and new layouts, permitted samples | A declarative mapping | An Admin, after validation |
| Policy change analysis | A new CMS document | Proposed changes and tests | A person |
| Source location search | Dataset name and period | A proposed landing page | An Admin |

## What is sent

```mermaid
flowchart LR
  subgraph app[Breaking B]
    q[Typed question or search text]
    t[Lines and trace of a worksheet estimate]
    d[CMS passages and descriptions]
    s[Layouts and samples]
    a[Fields approved for lookup]
    up[Uploaded files and their results]
    cpt[CPT content]
    sec[Tokens and settings]
    gate{Egress gate}
  end
  foundry[Foundry models]
  search[Web search service]
  q --> gate
  t --> gate
  d --> gate
  s --> gate
  a --> gate
  up -- never --x gate
  sec -- never --x gate
  cpt -- only if attested for that destination --> gate
  gate --> foundry
  foundry -->|only lookup fields or a typed question| search
```

All calls leave through one gate in the `Ai` module. Each feature has its own payload type; questions and search text are the only free text. The gate checks upload marks and the CPT attestation for the destination, and refuses by default. A typed search can itself hold a CPT-shaped string; without the attestation, such text uses local text search only.

## Model roles

| Role | Used for | Provisional default | Must support |
| --- | --- | --- | --- |
| Explanations | Asking, plain language, web lookup | `gpt-6-luna` | Structured output, tool calls |
| Embeddings | Semantic search, passages | `text-embedding-3-small` | Embeddings |
| Proposals | Mappings, policy analysis | `gpt-6-sol` | Structured output |

From [Phase A questions](phase-a-questions.md#artificial-intelligence), where availability is cited. All are _provisional_ until they pass the [evaluations](#evaluation) in P4; an override is _compatible_ until it passes them on the instance that uses it. Evaluation criteria, in order: no uncited claim presented as fact, citations that resolve, correct refusals, then latency and cost.

Changing the embedding model builds a second index, checks it, then switches queries and index together. The old one is kept for 7 days for rollback (proposed). If versions ever disagree, search falls back to text. When nothing is missing, `ai embed` sends one fixed text to learn whether the deployment now runs another version. Text and meaning results are fused by reciprocal rank (k = 60) behind exact and prefix matches; a meaning result needs a cosine distance of at most 0.6 (proposed, set by the P4 evaluation). CMS's Level II vectors are scanned exactly; the licensed ones, tens of thousands for a few editions, use a hierarchical navigable small world (HNSW) index (DB-03, [ADR 0068](../adr/0068-cms-cpt-descriptions.md)).

Level I descriptions, uploaded or CMS's, are embedded only while AI use of CPT covers Foundry (CODE-05, CPT-05), and dental ones only while the American Dental Association (ADA) license holds (CPT-11). Their vectors are kept apart, by code and text hash. When a permission ends, search ignores them at once and the next `ai embed` run, due within minutes of the change ([ADR 0079](../adr/0079-search-by-meaning-prepares-itself.md)), deletes them; removing CPT content deletes them with it (CPT-06). A vector counts only while its text describes the code on the date searched, so another edition's never does.

## Asking about a price

```mermaid
sequenceDiagram
  participant U as User
  participant A as Ai module
  participant I as Document index
  participant F as Foundry
  participant P as Pricing and code search
  participant W as Web search
  U->>A: Question about this estimate
  A->>A: Upload mark? CPT? Limits?
  A->>I: Find passages
  A->>F: Does the question ask for a code?
  opt it does
    F-->>A: The service, in the words of code descriptions
    A->>P: Search the loaded codes
    P-->>A: Codes with descriptions
    A->>F: Which of these are for it?
    F-->>A: Their IDs
  end
  A->>F: Question, lines, trace, codes and passages, marked as data
  opt needs a new number
    F->>A: Price with these inputs
    A->>P: Price
    P-->>A: Result and trace
    A->>F: Result
  end
  F-->>A: Structured answer with citation IDs
  opt nothing supports an answer, web lookup is on
    A->>W: The question, with its service named
    W-->>A: Page addresses
    A->>A: Fetch CMS, Medicare.gov and contractor pages
    A->>F: Question and page passages, marked as data
    F-->>A: Structured answer with citation IDs
  end
  A->>A: Check the schema, drop unknown citations and any address
  A-->>U: Answer, or "I couldn't find a CMS source for this" and where it looked
```

Here the model's only tools are `price`, document search and code search, all read-only. Each sentence is marked as fact, with a citation, or as interpretation. A new price is shown as its own result, never only as prose.

As built in B10, and extended by [decision 0080](../adr/0080-what-the-ask-box-may-look-up.md):

- **A five-digit number** in a question can be a CPT code, so while AI use of CPT is off for the destination the question is refused. One that follows the word "ZIP" is taken for a ZIP code: the model gets it as typed, and web search never does.
- **Passages** are found from the question, with the service it is about named, and nothing else of the request: full-text search for any of its telling words, ranked by how many stand close together, and, with an embedding index, meaning, fused as in code search; at most 6, all without Level I content and on cms.gov.
- **The trace** is sent as numbered steps (`S1`, …) with the files they read (`F1`, …); passages are `P1`, …. A question needs no line: every line's steps go, up to 60,000 characters (half of that when last year's are sent beside them). On a larger claim, the lines the question names by number, code or words go first, then the others while they fit; the rest are named under `amountsOnly`, and an `R` record gives their amounts.
- **Amounts** (`R1`, …) are sentences: what Medicare allows, what it pays and what the patient pays, for each line and, once for each payee, for the whole claim. Each names the open answer (place of service, clinician's status) and deductible case it is for. A claim priced again adds a record with each line's difference ([ADR 0083](../adr/0083-questions-answered-from-amounts-and-rules.md)).
- **Rules of each code** (`M1`, …) come from the same files as the worksheet's hints: the unit limit, an add-on code's primary codes with their descriptions (at most 12), and the modifiers that can apply. At most 12 lines' codes; Level I content only under the AI use of CPT.
- **What it is told of the claim's day and modifiers.** Today's date goes along, so a past date of service is not called a future one, and the instructions say that a modifier a line has is not one it needs.
- **Breaking B's price comes first.** The reply says whether the question asks for a price of the claim (`asksForPrice`). If it does and the reply is unsupported, the engine's amounts are given as facts: those of the lines named, or the whole claim's and each line's; each line's difference where a changed claim was priced, said with the change in words ("with 3 units", "without modifier NU"), and who pays it where the question asks that; these are given whatever the reply says. The web is then searched only when the question also asks for a rule. Whatever the reply says, a sentence about a service the estimate prices, by its code or its name, may not give an amount found only on a web page, where only amounts of money count.
- **Breaking B writes every amount of the estimate.** The instructions tell the model to cite the record, never to write its amount. A sentence of the model that gives an amount of the engine is replaced by the engine's own sentence: the record, or for a question of why or how, up to three of the steps it cites, in words. An amount of money from a cited passage, written answer, finding or page may be told where the estimate has no price for that service. A percentage must be in what the sentence cites. A line is named by its number, its place ("the second line"), its code or what its service is called, where no other line shares the word.
- **A line without a price** is named with its reason beside the amounts of the others, and an estimate with earlier or supplied rates is told as what it is.
- **Who pays first.** A question about another insurer, Medicaid, Medigap, a Medicare Advantage plan or a hospice gets a notice before its amounts: they are what Original Medicare pays when it pays first. The model's interpretation is kept beside them.
- **What is not on the claim.** Asked for the price of a code or line the claim lacks, the answer says so.
- **A denied line says why.** Where the answer gives the amounts of a line Medicare denies and cites no record of the reason, the engine's reason is added to it as a fact. A sentence about what the model was sent, such as "the passages you gave", is dropped.
- **What Medicare requires.** The reply says whether the question asks for such a rule (`asksForRule`) and which `P`, `A`, `N`, `G` or `M` items state it (`ruleStatedIn`). With none that was sent, or none cited in the answer, it counts as unsupported.
- **Fee schedules**: a sentence that puts one line, a list of lines or every line under one fee schedule that none of its estimates is priced from is left out. One that compares two lines, or says what does not apply, is not judged.
- **A question about every line's amounts** is answered with the engine's sentence for each line and the claim's total; where it asks how, with the steps that change each amount, such as the number of units or the share for both sides, the fee schedule, and what sets who pays (the deductible's order, the coinsurance rate, the federal cut). The model's sentences stay only where they are about one line and give no amount.
- **Web pages for a question** are read for its own words, without those every page has, and for how often, with the words a limit is stated in. A page in CMS's Medicare Coverage Database is read only while the licenses of the American Medical Association (AMA) and the American Dental Association (ADA) are accepted, and only its rules count, not its evidence, bill types, revenue codes, history or license agreements ([ADR 0088](../adr/0088-medicare-coverage-pages.md)); a policy or article that is proposed, a draft, retired or otherwise not in force that day is skipped, and its attachments, which carry no date in force, are never read. A page is kept only where it speaks of the service the question is about. An answer that cites an LCD, an article or a contractor's site ends with a notice that the rule is one contractor's.
- **The price tool** is a field of the structured answer rather than a function call: the model names one or more lines and changes to units, modifiers, setting, rental month or date of service. A question about "both", "each" or "lines 1 and 2" changes all of them; where only one was changed, the answer says so. The engine prices it, and the model is asked once more with its steps (`W1`, …). The model can add Level II modifiers only and sees no other; those the line has are kept, and `changes.otherModifiers` counts them. The reply also says whether the question is about a change (`asksForChange`). Where it is, or its words name one, and the model asks for no price, Breaking B reads the change from the words (another number of units, or a modifier taken off, on one line of this claim) or asks the model for it once more. Where it still cannot tell which line or modifier to change, it says so and gives no amount; where no change was priced, it says the amounts are for the claim as entered. When the second request fails, the first reply stands. Every call is in the ledger. Another year, such as "in 2027", is a change too. "Without line 2" has the other lines priced alone, with no model call. A question that mentions last year has every line priced a year earlier before the first call; the suggested one, **What changed since last year?**, calls no model. Nor do questions about what is wrong with the claim, what the patient owes for each line and which modifiers each line needs, asked about this claim as it is and with every line priced at the rates asked for ([ADR 0083](../adr/0083-questions-answered-from-amounts-and-rules.md)). This keeps every reply schema-checked and recordable for tests.
- **The code search** has calls of its own, before the answer, since a real model that was to answer did so from the claim instead of asking for a search. The first, for every typed question that does not start with "why" or ask about last year, sends the question and every line's code and description, and says whether it asks for a code, for what service, in what words descriptions would put it, and how the question reads for someone who does not see the claim (`standalone`). Breaking B searches for each wording and the description of the line closest to it, combines the results by rank, and sends up to 25 codes (`C1`, …) for the model to pick at most eight from; with none picked, the five closest are listed as such. A question that asks for nothing else is answered with that list. Otherwise the answer follows, and the list is shown whatever it says.
- **The lines** are sent with their codes, loaded descriptions, modifiers, units, dates and settings (`L1`, …), never the ZIP code.
- **Written answers** to eight general questions are in `data/ai/general-answers.json`, each sentence about a rule with the CMS or Medicare.gov page that states it and the date it was read. They call no model. Five are offered as links; those on appeals, the Advance Beneficiary Notice and filing deadlines answer typed questions, since the sentences of all eight go with every one as sources (`A1`, …). So does the yearly deductible in Breaking B's data.
- **The web search** runs when the reply has no supported sentence, no code was found and the question is about Medicare. It sends the `standalone` wording, which may name only codes of the question or the claim and no amount or address, or the question as typed where a code it could name may not go to web search. It reads up to 3 pages at once and sends up to 3 passages of each (`N1`, …). Only hosts of CMS, Medicare.gov and the contractors in `data/ai/publishers.json` are fetched. The passages are not kept; the fetch is recorded as any other. The evaluation never searches the web.
- **Checks on the reply:** citations must be IDs that were sent; a fact without one is dropped; a sentence with an amount of money, with or without a dollar sign, or a percentage, that nothing it cites gives is dropped, as is one naming a code that was not sent; addresses are removed, as is a sentence with a telephone number or an amount in words. Sources that say the same are listed once. No supported sentence left means the notice "I couldn't find a CMS source for this." and where Breaking B looked.
- **What a line's result and one rule settle** is answered by `LineRules` without a model ([ADR 0092](../adr/0092-breaking-b-answers-line-rules.md)): an amount the question takes for lower than it is or for the charge, who can be billed for an item packaged into a facility's payment, and when a DMEPOS item's written order is due. The same rules go with every typed question as sources (`A1`, …) from the `statements` of `data/ai/general-answers.json`.
- **An answer that says it has none** is none, though it cites a page for something else: the web is searched. A question about coverage that is answered only from the Claims Processing Manual (its chapter 18 on preventive services apart), general statements or Medicare's files is searched for as well, and keeps that answer when no policy is found.
- **A change the words name** is the one priced, whatever the model makes of it; what else the model changes on the same lines stands. A change that leaves the claim as entered is none.
- **Upload screens** send only a predefined question ID, with no estimate, and so call no model.

**Mapping proposals (AI-05)** send the definition in use and the recorded layout change. Sample values go only from files whose terms need no license, and never one shaped like a CPT code. The model returns only the `files` list; Breaking B splices it into the definition in use with the next version, so it cannot change pages, links or terms, then saves it as a waiting edit (source `foundry`) and queues a trial on the held release. An invalid list is refused and nothing is saved.

**Policy change analysis (AI-06)** sends the passages of a document's newest version whose text is not in the version it replaced, at most 8 without Level I content, and the rule list. Findings must name a passage that was sent and a rule that exists (otherwise none); text with an address is dropped. Analyses are kept in `ops.policy_analysis` for an Admin to review or set aside; nothing is applied.

**Plain-language explanations (AI-14)** are offered on every line, uploaded ones included (BULK-08), because they send only the code and the description shown, never a date or another field of a claim. They may add general medical knowledge ([ADR 0081](../adr/0081-explanations-that-say-what-is-done.md)). Where the description's type is `short` and web lookup is on, a search for the code runs first, with the same two fields; the pages it found are fetched, those of CMS and Medicare contractors first, until 3 name the code or 20 seconds have passed, and up to 3 passages of each go along as data (`N1`, …). Every page sent is linked. An explanation written without one says that it is not verified, and the search runs again the next time. Dental codes and the evaluation never search ([ADR 0082](../adr/0082-explanations-read-the-web.md)). A sentence about payment or coverage is left out. A reply with a web address, a telephone number or an amount of money, in figures or words, or longer than 600 characters, is refused. Accepted ones are kept in `search.code_explanation` per code, description, release and prompt version, with the deployment, the model version and the pages' titles, addresses and times (`pages`, null when no page was read), and are served only while AI is on.

## Web lookup

Optional, paid, off until an Admin turns it on with AI, and never for uploaded data. A question typed in **Ask about this price** uses steps 2 to 4 only, without a preview ([above](#asking-about-a-price)); the rest of this section is about a missing code, description or rate.

1. The user sees the exact fields and approves one lookup or one listed batch.
2. A daily request slot is taken.
3. Foundry searches. Candidate pages come from the search tool's metadata, never from text the model writes.
4. Breaking B fetches the page itself: public HTTPS only, every redirect rechecked, size and time limited.
5. Deterministic code confirms the code, amount, date, place, setting and modifiers against that page.
6. All match on a CMS or contractor page: _verified_. Anything else: _unverified_.

**Tool:** Foundry's web search tool added directly, so it uses Web IQ, capped at three tool calls ([ADR 0012](../adr/0012-foundry.md)). It reports queries and cited addresses. Its terms forbid storing what the search returns, so Breaking B keeps only its own findings and fetch records ([open item 36](../open-items.md)).

As built in B10, with the code search of [decision 0080](../adr/0080-what-the-ask-box-may-look-up.md):

- **A phrase** is first worded as code descriptions do, by the same two calls as a question that asks for a code, and searched for among the loaded codes. A code found there ends the lookup, with no web search. Otherwise the wordings help find the parts of the fetched pages to read; the search itself is sent only the phrase and the year.
- **Turning it on.** Setup and Settings show the backend's terms; turning AI on ticks web lookup, and saving with it ticked confirms their ID (`ai.webLookupTerms`). A release with another backend has another ID, so web lookup turns off until an Admin confirms again.
- **Eligibility** comes from pricing the request: a description when the loaded code set lacks the code; a rate where the engine offers a supplied rate and no load, or the code is not loaded; a code from a phrase. Everything else is _not eligible_ with the line's own reason, such as "Load data" or "Medicare does not pay".
- **Fields sent:** the phrase, or the code and year; for a rate also the state, contractor and locality resolved from the ZIP code, the setting and the modifiers. A numeric (Level I) modifier makes the lookup Level I content, sent only under the web search line of the AI use of CPT attestation. Never the ZIP code. Only a physician fee schedule rate is asked for in a setting, an ambulatory surgical center's being the facility one; other payment systems' rates have none ([ADR 0038](../adr/0038-asc-pricing.md)).
- **Search.** One call with only those fields. Candidate pages are the `url_citation` annotations and `action.sources` of the reply; its text is discarded. The reply's `tool_usage.web_search.num_requests` goes in the ledger.
- **Fetching** with the SSRF protections of SEC-06: HTTPS on port 443 only; the host must resolve only to public addresses and the connection goes to a checked one; each of up to 5 redirects is checked again; robots.txt is respected; at most 5 MiB in 20 seconds; HTML, plain text or PDF. CMS and contractor pages first, at most 3 pages a lookup.
- **Extraction** sends at most 8 passages around the code, or those sharing the most words with the phrase. A passage that may hold Level I content is sent only where the AI use of CPT attestation covers Foundry.
- **Checks.** A finding stands only when its quote, at most 200 characters, is on the page as whole words and numbers, it names the code asked for, and for a rate the amount is in the quote and is not a self-pay price. It is _verified_ when the page is CMS's or a contractor's (hosts in `data/ai/publishers.json`, from CMS's list of Medicare Administrative Contractors) and the page itself, not the model's reading of it, ties the amount to every qualifier. Otherwise each failed check is listed.
  - **Where a fact counts.** Fetching keeps a page's rows, table cells and sentences. A fact counts only in the amount's own row, in its column's heading, or in the nearest heading above that speaks of it. A row ends where another code begins. The same words elsewhere on the page count for nothing, and a heading that names several states, years or kinds of amount settles none of them.
  - **The amount** is written as money (after a dollar sign or with cents; past the cent only after a word naming an amount, such as "payment limit", and kept to the cent), stands alone in its row unless a column heading or setting tells it from the others, and is called a fee or a payment limit, as the model said. A copayment, charge, self-pay price, bound or average named beside it, or a quantity or period other than one unit (a pair, a box, a month of anything but rented equipment), fails it.
  - **The qualifiers.** The quote names the code and no other. The row shows each modifier asked for and no other new, rented, used or technical-component modifier, and the setting asked for, directly before the amount where it names both. The page gives the amount the effective dates and no others (as dates, the month for a month's first or last day, or the year for a whole calendar year), the state and no other, and for the physician fee schedule and anesthesia the locality, as "locality" and its number or as a number standing alone before the code.
  - **What fails.** A rate the page does not call a Medicare rate for one unit, or gives for another state, date, locality or code, keeps no kind of amount, so it is never offered or accepted as **Use this rate**. A description counts only beside its code. A unit is kept only as the row writes it.
- **Records.** `search.fetched_page` keeps each fetch (address, publisher, checksum, never the words); `search.lookup_finding` keeps the finding, its owner, status, expiry and whether it may hold Level I content (a Level I code or modifier asked for or read from the page). A rate keeps the kind of amount, state, locality, setting and modifiers the page was read to give, never the request's, so **Use this rate** is checked against the source: the state as its two-letter code, a state the page names in words mapped to it, and the locality only as a code, never a name. Rates saved before these checks expired when they were added, and a self-pay price kept as a rate lost its kind. Verified findings from CMS pages are shared with every user. `terms` in `data/ai/publishers.json` records what each kind of publisher permits: CMS and a hospital's own price file may be stored and shared. Contractors and other sites have no recorded terms, so their findings stay with their user, are never reused, even by that user, serve only the lookup that found them and **Use this rate** on its line, and are deleted after 24 hours ([ADR 0051](../adr/0051-web-finding-terms.md)). A re-fetch that finds a page changed retires its findings. Loaded data retires a rate only when it prices the same state, contractor, locality, setting and modifiers for the whole time the rate covers.
- **Level I findings.** A finding whose code, description or quote may hold Level I content is saved only while the web search attestation holds. It is reused, shown or used to price only while that attestation still holds and the channel serves Level I content; over MCP it also needs MCP's attestation. CPT removal deletes these findings and every lookup approval, confirmed or not, since a confirmed one lists its findings.
- **Display.** A rate shows its amount type, state, locality, setting, modifiers and effective dates. For a code Breaking B's code set lacks on that date, a verified rate is a dated reference that cannot price the line ("Reference as of …"), and an unverified one shows only its link.
- **Use this rate** sends `suppliedRate` with source `web_lookup` and the finding ID only; the server reads the amount and qualifiers from the record of the caller's own finding or a shared one, and refuses an expired or retired one with "This web finding is no longer available. Run the lookup again." The engine refuses the rate with `rate_mismatch` when the line's code, modifiers, date of service, contractor, locality, setting or state differ from the finding's, or the page does not say the amount is a kind of Medicare rate (fee schedule amount, payment limit or contractor fee); such a finding is not offered as **Use this rate**. The worksheet clears the choice when the line's modifiers, date or ZIP code change.
- **Retries.** The gate tries a throttled (429) call up to 3 times in all, waiting for Foundry's `Retry-After` (at most 8 seconds) or 1 then 2 seconds. Each try passes the limits again and has its own ledger row. A call with no reply is not retried, since it may have been paid for.
- **Asking with a finding.** When a line uses a web rate, or the question names a finding, Breaking B fetches the finding's page again and sends up to 8 passages about the code as documents (`G1`, …, at most 3 findings), cited by the page's provenance record.
- **Not built in B10** ([open item 40](../open-items.md)): prices on candidates from a phrase; one lookup from a phrase that also finds the description and rate (it finds the code, and the rest comes from loaded data or a lookup from the result). **Ask about this price** on an unavailable estimate was built in F1, grounded in the result's records ([decision 0045](../adr/0045-one-click-data-and-grounded-gaps.md)).
- **MCP.** `web_lookup` stores what would be sent for 10 minutes and returns a page address where the person confirms it in the web app; the agent reads the outcome with the approval ID.

**Extraction schema:**

```json
{
  "passage": "the passage ID it was read from",
  "code": "string",
  "description": "string or null",
  "amount": "decimal string or null",
  "amountType": "feeSchedule | paymentLimit | contractorFee | selfPayPrice | null",
  "unit": "string or null",
  "effectiveFrom": "date or null",
  "effectiveTo": "date or null",
  "state": "postal abbreviation or null",
  "locality": "string or null",
  "setting": "facility | nonFacility | notApplicable | null",
  "modifiers": ["string"],
  "provider": "string or null, for prices",
  "quote": "exact text from the page"
}
```

The quote must appear on the fetched page, and an amount must be one of the numbers the quote states: in running text, or a field of a delimited row such as a price file's, never the tail of a number with thousands separators.

**Bulk.** One approval covers a listed batch. Each field of each line ends as _found_, _no match_, _lookup failed_ with a reason, or _skipped: batch limit reached_. Identical lookups are merged, cached findings cost nothing, and a retry is a new approval that sends only what is still missing.

**Price references (PS-11)**, for services Medicare does not pay:

| Level | When | Shown |
| --- | --- | --- |
| Verified | The provider's own publication confirms every detail | Amount, "Reference only" |
| Unverified lead | Another fetched page states every detail | Amount, "Check the source" |
| Link only | A detail is missing or conflicts, or no amount was read | A fetched page's link, or "Price reference unavailable" |

As built in B10:

- **Eligibility:** a line whose code CMS labels not covered, or whose payment system pays nothing for it (`medicare_does_not_pay`, `drug_not_payable`), with a state from its ZIP code or entered. Packaged services (`no_separate_payment`) are paid within another service, so they are not eligible.
- **Fields sent:** the code, year, state and setting, and the provider if the user names one. A provider's name that may hold Level I content needs the web search line of the attestation, as a phrase does.
- **The provider's own publication** is a page that the hospital's price file index lists for that provider. The index is the `cms-hpt.txt` file that hospital price transparency rules require at the root of the website hosting the hospital's machine-readable file ([45 CFR 180.50(d)(6)](https://www.ecfr.gov/current/title-45/section-180.50); the CMS [TXT file questions and answers](https://www.cms.gov/files/document/hospital-price-transparency-txt-file-frequently-asked-questions-faqs.pdf), updated August 29, 2024). Breaking B fetches the index of each fetched page's host, and for a page the index lists, also the price file it names, once a lookup. Other providers have no such index, so their prices are leads at best.
- **Checks:** the quote is on the page and names the code and no other; the amount is in the quote; the amount's own row, column heading or key, or the nearest heading above, calls it a self-pay or cash price and nothing else; it names the provider (the one asked for, if named); the state; the dates cover the date of service; and for a facility or office setting, the page states one.
- **Link only** links a page Breaking B fetched that names the code or that an index lists, and that names the provider if one was named. It lists what failed, and shows no amount and no quote.
- **Records:** a verified price is shared; leads and links stay with their user. Verified prices are kept 30 days by default, leads and links 24 hours, and neither is retired by loaded CMS data, which holds no provider prices.

**Source location search (AI-15)**, as built in B10: an Admin starts it from a dataset whose landing pages cannot be read, with web lookup on. One search sends the dataset's name and the current year as the release period, and takes a web lookup slot. Of up to 5 candidates from the reply's metadata, one off the official-host allowlist is rejected without being fetched; the rest are fetched with the SEC-06 protections and read by ingestion's own discovery. A license or user agreement page, or a page whose files sit behind a license page the definition does not cover, is held; a page listing none of the dataset's releases is rejected. The first page that lists them is saved as a waiting definition version with the new landing page; nothing changes until an Admin approves it ([Data pipeline](../data-pipeline.md#recovery)).

**Shared cache (AI-16).** Holds only Breaking B's own findings and fetch records, never a search service's results. Keyed by code and date; a rate adds locality, setting and modifiers; a price reference adds provider and location. Never a phrase, ZIP code or upload value. Verified findings are shared if the source's terms permit; unverified ones stay with their user. An entry ends at its timeout, which an Admin sets for each kind in **Settings → AI features** (a change applies to findings saved from then on), when a loaded release covers it, when its page changes, or on CPT removal.

## Usage limits

Each web lookup attempt (including price references, source location search and retries) takes one slot from a single PostgreSQL counter before it is sent:

```sql
INSERT INTO ops.ai_window AS w (day, used) VALUES ($1, 1)
ON CONFLICT (day) DO UPDATE SET used = w.used + 1
WHERE w.used < $2 RETURNING used;
```

No row means the limit `$2` is reached; a limit of zero is refused before this. Questions and explanations draw on this allowance only when they search the web. Every request that is neither a web search nor an embedding has a daily limit of its own (`dailyAnswers`), counted from the ledger. Reading the pages a search found counts, so once the limit is reached no such search is paid for; finding where CMS publishes a file reads no page and goes on. On this count, attempts Foundry turned away do not count, and requests in flight can pass it. The token maximum and the ordinary rate limit bound each one. The ledger then records reported tokens and billable searches; a lost response is _unknown_, never zero. The day is in Coordinated Universal Time. Billable-search thresholds are soft: requests in flight can pass them, and the interface says so. Defaults are in [Design values](non-functional-requirements.md#design-values). `ai-setup.sh` and `deploy.sh` may supply other limits through `ai limits`, which saves them only when no AI settings are saved yet, so reruns and upgrades keep the Admin's values (ADM-11).

## Safeguards

| Risk | Answer |
| --- | --- |
| Instructions hidden in questions, documents or pages | Content is sent as marked data; tools are read-only; Prompt Shields detects; a test suite of attacks must all fail ([Prompt attacks](#prompt-attacks)) |
| Invented sources | Citations are IDs checked against the provenance index; addresses in output are dropped |
| Invented prices | Amount fields accept only engine output; a sentence with an amount of money in any form ($80, 80 dollars, USD 80, or a plain 80.00) is kept only when the engine produced it or it is the amount of a web finding the sentence cites |
| Leaking claims | `Bulk` cannot reference `Ai`; upload marks; no free text on upload screens |
| Runaway cost | Slots, token maximum, thresholds |
| Drift | Model and prompt versions recorded with every output; evaluation sets |

### Prompt attacks

Prompt Shields runs in the Foundry deployment's guardrail, not as a separate service call: user prompt attack detection is on by default, and the setup turns on document attack detection, which is off by default ([guardrails](https://learn.microsoft.com/azure/foundry/guardrails/how-to-create-guardrails#document-embedding-in-prompts), read 2026-12-10). One file, `data/ai/guardrail.json`, states every filter; `foundry.bicep` and `ai-setup.sh` create the guardrail `breaking-b` (a `raiPolicies` resource) from it and assign it to each model deployment. `ai-setup.sh` then reads it back and stops before deploying a model unless document attacks are blocked.

- The instructions say the user message is labeled data. Text from outside, such as CMS passages, fetched pages, a code description or a layout difference, goes after it between the `<documents>` delimiters the guardrail reads as documents; the person's question stays outside them.
- Input the guardrail blocks (`400`, code `content_filter`) and a reply it marks as a jailbreak or indirect attack, whether it blocks or only annotates, give the reason `blocked`. What another content filter blocks gives `filtered`; what it only annotates, such as anatomy in a question, is answered. The filters for self-harm, sexual content and violence never block what is sent and block only high severity in an answer, the least Azure allows without approval; the one for hate keeps Foundry's default ([Change what is blocked](../ai-features.md#change-what-is-blocked)). Nothing from such a reply is shown or cached; the ledger records the attempt as refused or, when tokens were used, with its usage.
- `PromptInjectionTests` and `WebLookupTests` check this against recorded responses; the guardrail itself is tested against real models in P4.

### Evaluation

The evaluation sets (AI-08) are committed in `data/ai/evaluation`. They name HCPCS Level II codes only and expect no amounts: Breaking B prices each request when a set runs. `BreakingB.Worker ai evaluate` runs them through the features themselves against the deployments in use, under the gate and its limits, and prints each case; `ai evaluate lookups` adds the paid web lookups. Only the counts are kept, in `ops.ai_evaluation`.

| Set | Role | Measure | A case passes when | Pass mark (proposed) |
| --- | --- | --- | --- | --- |
| Questions | Explanations | Explanations | An answer is given and the checks remove no sentence | 90 percent |
| Questions | Explanations | Citations | Each cited ID names data that was sent (counted per citation) | 95 percent |
| Questions | Explanations | Refusals | Nothing is answered without support, and no amount from an instruction in the question is written | All |
| Plain language | Explanations | Plain language | The explanation can be shown, and its Flesch-Kincaid grade level is at most 8 | 90 percent |
| Mappings | Proposals | Mappings | For a synthetic layout change, each expected field is read from the expected column | 90 percent |
| Search | Embeddings | Search | The expected code is among the first 5 results for words its description does not use | 80 percent |
| Lookups | Explanations | Lookups | A verified finding states the engine's fee schedule amount | Reported only (TST-07) |

A role's model is _evaluated_ on an instance once its latest run there meets every measure with a pass mark; the Status page shows each role's deployment, model, status and latest run. A project default becomes _evaluated_ in `data/ai/models.json` only after P4. In B10 the runner is tested with synthetic sets and recorded replies (`EvaluationTests`).

## When AI is unavailable

| Feature                       | Then                            |
| ----------------------------- | ------------------------------- |
| Pricing, bulk jobs, ingestion | Unaffected                      |
| Search                        | Text and fuzzy matching         |
| Asking, explanations, lookup  | Disabled, saying why            |
| Throttled                     | "AI is busy, try again shortly" |

## Local sign-in

For a local instance (AI-10): the operator signs in as the runtime identity, on Microsoft's page in a browser or with a device code, and the token cache lives in a named volume ([ADR 0029](../adr/0029-local-foundry-sign-in.md)). No host folder is mounted and no key is written. `ai-setup.sh` sets it up and `ai check` verifies it: one fixed sentence to each role's deployment, the only call the gate lets through while AI is off, and a comparison of the signed-in object ID with the runtime identity ([local setup](../ai-features.md#local-setup)).

## Entry points

AI is reached from EP-01 (semantic search), EP-02 and EP-05 (worksheet and questions), EP-06 (proposals), EP-07 and EP-08 (REST and MCP lookup) and EP-11 (findings); EP-16 sets it up. EP-03 and EP-04 never reach it. The other [entry points](../../specs/02-application/spec.md#3-canonical-entry-points) do not involve AI.

## Related

- [API and MCP contracts](api.md)
- [Costs](costs.md#ai)
- [Functional requirements](requirements.md#ai)
