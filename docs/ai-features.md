# AI features

Breaking B uses Microsoft Foundry to explain results, search by meaning, propose data adaptations and, when an Admin turns it on, look up missing codes and published rates on the web. Artificial intelligence (AI) never calculates a price. How each feature works, and what is sent to Foundry, is in the [AI specification](specification/ai.md).

## Contents

- [Local setup](#local-setup)
- [Prompt Shields](#prompt-shields)
- [Plain-language explanations](#plain-language-explanations)
- [Ask about this price](#ask-about-this-price)
- [Web lookup](#web-lookup)
- [Administration](#administration)
- [Related](#related)

## Local setup

`scripts/ai-setup.sh` connects a local instance (the [Docker Compose stack](deployment/docker-compose.md)) to your own Foundry resource ([ADR 0029](adr/0029-local-foundry-sign-in.md)). Azure deployments get Foundry from `deploy.sh` instead. Nothing it writes holds a key or token, and it turns off the access keys of a resource it creates; for one you already had, it says when keys are still on and how to turn them off.

**Needs:** a pay-as-you-go or other paid Azure subscription, the Azure command-line interface (CLI), `curl`, `jq`, Docker, running, with Docker Compose, and two accounts:

| Account | Is for | Sign in with it |
| --- | --- | --- |
| **Yours** | Creating the Foundry resource. It is Owner of the subscription, or Contributor with User Access Administrator | In the terminal, at `az login` |
| **Breaking B's**, the **runtime identity** | Calling the models, and nothing else. The next steps make it; it needs no role from you | In a private browser window, so that the two are not mixed up |

**1. Make Breaking B's account.**

1. In the [Microsoft Entra admin center](https://entra.microsoft.com), in the directory your subscription belongs to, open **Users → New user → [Create new user](https://learn.microsoft.com/entra/fundamentals/how-to-create-delete-users#create-a-new-user)**. Name it, for example, `breakingb-ai`, copy its password and give it no roles.
2. Open the user and copy its **Object ID**.
3. In a private browser window, sign in at <https://mysignins.microsoft.com/security-info> as this user. Change the password and set up the second factor Microsoft asks for. Until then its sign-in elsewhere can be refused with error 530035.

**2. Run the script.** Sign in as **yourself**, choose the subscription in the list, and paste Breaking B's Object ID:

```sh
az login --use-device-code
scripts/ai-setup.sh --runtime-object-id 00000000-0000-0000-0000-000000000000
```

The script suggests the subscription you chose; press Enter to accept it. If your directory [blocks sign-in with a code](https://learn.microsoft.com/entra/fundamentals/security-defaults#block-device-code-flow), as those created since July 1, 2026 do, use `az login` in a terminal that can open a browser.

**In Windows Subsystem for Linux (WSL),** `az` can be the Windows program by mistake, which fails with messages about `CMD.EXE` or UNC paths. `type -a az` must list a path such as `/usr/bin/az` first, not one under `/mnt/c`; otherwise [install the Azure CLI for Linux](https://learn.microsoft.com/cli/azure/install-azure-cli-linux) in WSL and run `hash -r`.

The script first checks that Docker is running, starts Breaking B if it is not running yet, and waits until it answers. If any of that fails, it stops there, before anything exists in Azure. Then it:

1. Checks the Azure sign-in, and that Azure AI services are switched on for the subscription; if not, it stops with the command that does it.
2. Asks for the resource group, region and Foundry resource (each question says what Enter gives), and a model for each role from `data/ai/models.json`, or an existing deployment of yours. It checks that each model is offered in the region and not retired, and that the quota has room for it. When one cannot be used, it says why, lists the models that can, newest first with their free quota, names those your quota has too little for, and asks for another; with `--yes`, or without a terminal, it stops and prints the lists and the command to run next. The list holds Azure OpenAI models only and leaves out by name those made for something else, such as speech; a model outside it can still be typed. It also checks that your account may assign roles. A deprecated model is planned with a warning, since Microsoft lets only subscriptions that deployed that version before deploy it again. It then shows what it will create and asks before changing anything. For each role, the plan shows:
   - the billing route: **sold by Azure** for Azure OpenAI models, otherwise a pointer to the model card;
   - the capabilities the role needs;
   - the model status (AI-12): a committed default keeps its status (**provisional** until evaluated); an override or an existing deployment becomes **compatible** once step 7 passes.

   The model catalog has no documented capability names, so step 7, a real call, is the capability check ([open item 38](open-items.md)).

3. Creates the resource group and Foundry resource, tagged `managed-by=breaking-b`, unless you named existing ones.
4. Deploys each role's model with a limit of 100 thousand tokens per minute each, and 500 for search by meaning, which reads every description and document once. When your quota has less free, each gets what there is, shared between roles on one model; below 10 the script stops, since single questions would be refused. `--capacity` and `--embeddings-capacity` choose other limits. A limit is not something you pay for: you pay for the tokens used. On an existing resource it stops before changing anything if a deployment with the name it would use exists and no earlier run created it; name that deployment with `--<role>-deployment` instead.
5. Gives the runtime identity the Foundry User role on that one resource, and nothing else. It refuses your own account as the runtime identity.
6. Writes the endpoint, deployment and model names and the runtime identity's object ID to `.env`.
7. Recreates the app and every running service that reads the Foundry settings (`ingest`, `jobs`) so all of them use the same ones, and runs `ai check` in the app. With `--skip-check`, it prints the commands to run later instead. The first time, it asks you to sign in **as the runtime identity**, not as yourself: open the address it prints in the private window. Microsoft's page then comes back to a port on your computer (8400 to 8409), open only while you sign in. If your browser is on another computer than Breaking B, add `--device-code` to sign in with a code instead. Right after it gives the role in step 5, Foundry can refuse the account for 5 minutes or more, so it checks again for up to 10 minutes. It ends with `AI: available`, or says what failed: a check names the deployment and prints Foundry's own answer. With the same resource and identity, a role whose new deployment fails keeps the deployment it had; with another resource, identity or sign-in client, every previous Foundry setting comes back, also when the sign-in fails. On a first setup the settings stay, so `ai check` can run again once the cause is fixed.

Then an Admin turns AI on in **Settings → AI features**; the **AI features** row on **Status** links to it. That ticks [web lookup](#web-lookup) too; untick it if you don't want it. Setup already asked whether Foundry and web lookup may have CPT codes; if that was left out, **Use CPT codes with AI** and **Use CPT codes in web lookup** are there too, ticked: untick them if your license does not allow it. Until then, `ai check` is the only call the instance makes. Within a minute, search by meaning starts getting ready; **Settings → AI features** and **Status** show how far it is, or that there is nothing to prepare until codes or documents have loaded ([search by meaning](search.md#by-meaning)). Until a resource is connected, the AI step of first-run setup and **Settings → AI features** open with a box that says so and links here.

**Running it again** updates the Foundry resource Breaking B uses: [Enter] keeps the resource, the models, their capacity and the runtime identity, and only what you type or pass as an option changes. A run that stopped partway goes on with the resource it created. To set up another resource, type another name.

Options, also settable as `BREAKINGB_*` environment variables or in `ai-setup.env` (flags win, then the environment, then the file, then a prompt):

| Option | Use |
| --- | --- |
| `--<role>-deployment NAME` | Use your existing deployment for `explanations`, `embeddings` or `proposals` |
| `--<role>-model ID[@VERSION]` | Deploy another model for the role; it shows as _compatible_ until evaluated |
| `--client-id`, `--tenant-id` | Sign in through a public client your tenant registered. Needed only when Microsoft says your organization blocks the default application; the script then says so. Give the client the redirect address `http://localhost` for mobile and desktop applications. `none` goes back to the default |
| `--device-code` | Sign in to Foundry with a code instead of a link |
| `--max-output-tokens`, `--daily-answers`, `--batch-requests`, `--daily-requests`, `--batch-searches`, `--daily-searches` | First-install usage limits: 100 to 100,000 output tokens a request, the model's reasoning included (16,000 at first); 1 to 100,000 AI requests a day (1,000 at first), web searches and search by meaning apart, but not the reading of the pages a search found; for web lookups, 1 to 500 requests a batch and 1 to 100,000 a day; 1 to 1,500 billable searches a batch and 1 to 300,000 a day; a batch no more than a day. Kept only if no Admin has saved AI settings |
| `--remove` | Delete what earlier runs created, in the subscription each was created in: the group and resource only while they carry the script's tag and hold nothing else, and a model deployment only while its creation time is the recorded one, so one made again under the same name is kept; the sign-in and its volume; and the `.env` settings. Anything it could not delete or look up stays recorded, and the run fails. The runtime identity itself stays: delete it in the Microsoft Entra admin center if you made it only for this, or choose **Revoke sessions** there if someone may have copied its sign-in |
| `--sign-in` | Only sign in to Foundry again and check; needs no Azure CLI |
| `--skip-check` | Stop after step 6 and print the commands to run later; needs no Docker |
| `--yes` | Ask nothing; use defaults |

`scripts/ai-setup.sh --help` lists the rest. On a terminal, this script and the deployment scripts print in color; set `NO_COLOR=1` for plain text. Files and pipes always get plain text.

**What the instance can do.** You sign in once: the instance renews the sign-in by itself, also after a restart, until the password changes, an administrator ends it, or it is not used for [about 90 days](https://learn.microsoft.com/entra/identity-platform/refresh-tokens#token-lifetime). It is kept unencrypted in the `foundry-sign-in` Docker volume, readable by the app user and by anyone who can read Docker's volumes on the host. The instance can do whatever the signed-in account can do in Foundry: with the runtime identity, only call models on that one resource. If you sign in with a broader account, the instance has that account's access. `ai check` prints the signed-in object ID and fails when it is not the runtime identity's.

**When it stops working.** `Sign in to Foundry again` means the sign-in expired or was revoked: run `scripts/ai-setup.sh --sign-in`. `Foundry refused this instance's account` means the account has no Foundry User role on the resource, or got it minutes ago. `Foundry has no model deployed under the name` means a deployment was renamed or deleted: run `docker compose exec app dotnet BreakingB.Worker.dll ai check` to see which, then `scripts/ai-setup.sh` again. `The answer was cut off at the output token limit` means the model used the whole limit, its reasoning included: raise it in **Settings → AI features**. `Foundry refused the web search` is about web lookup alone; `ai check` does not try a search, so it can still say `AI: available`. Pricing works without AI.

## Prompt Shields

`scripts/ai-setup.sh` and `deploy.sh` create a Foundry guardrail named `breaking-b` and give it to every model deployment they make. It blocks attacks typed in a prompt and attacks hidden in a document, which Foundry leaves off by default, and keeps Foundry's other default filters ([`data/ai/guardrail.json`](../data/ai/guardrail.json)). `ai-setup.sh` reads the guardrail back from Azure and deploys no model unless document attacks are blocked. Running either script again puts the guardrail back as the file has it. A deployment of your own, given with `--<role>-deployment`, is not changed; the script says when it lacks the protection and how to turn it on.

### Change what is blocked

Medical questions name anatomy, injuries and self-harm, so the filters for those get in the way as little as Azure allows:

| Filter | Questions and the pages sent with them (`Prompt`) | The AI's answers (`Completion`) |
| --- | --- | --- |
| `Selfharm`, `Sexual`, `Violence` | Never blocked | Blocked at high severity only |
| `Hate` | Blocked at medium and high severity, Foundry's default | The same |
| `Jailbreak`, `Indirect Attack` | Always blocked |  |
| `Protected Material Text`, `Protected Material Code` |  | Never blocked |

To tighten a filter, edit its entry in `data/ai/guardrail.json` and run `scripts/ai-setup.sh` again; for Azure, run `deploy/scripts/deploy.sh` from the same copy of the repository, since a release's own `deploy.sh` has that release's file.

- `"blocking": true` refuses what the filter finds; `false` lets it through.
- `"severityThreshold"` is the lowest severity that is blocked. The names run opposite to the strictness: `"High"` blocks the least, `"Medium"` is Foundry's default, and `"Low"` blocks the most.

Keep `"blocking": true` for the four content filters on answers: Azure lets [only customers it has approved](https://learn.microsoft.com/azure/foundry-classic/openai/how-to/content-filters) turn it off (read 2027-01-02). Keep both attack filters blocking too: `ai-setup.sh` deploys no model without the one for documents. When a filter blocks something, Breaking B says that Foundry's content filter stopped it, or that it was taken for an attack.

## Plain-language explanations

On the worksheet, **Explain … in plain language** sits beside a line's description while AI features are on and a Foundry resource is connected. Foundry says what is done or supplied and what it is usually for, from the code, the description shown, usually one the Centers for Medicare & Medicaid Services (CMS) published, and general medical knowledge. CMS publishes only a clipped description of most Current Procedural Terminology (CPT) codes, so for those Foundry also searches the web for the code while [web lookup](#web-lookup) is on: Breaking B gives it up to three pages that name the code, CMS's and Medicare contractors' first, and links each of them. Without such a page, the explanation says **No source page could be read, so this explanation is not verified**, and the next time someone asks, the web is searched again. Only the code and its description are sent, and each search is paid. An [uploaded American Medical Association (AMA) file](data-licensing.md) has the full descriptions, which need no search. It says what one unit stands for only when the description does. The result is labeled **AI explanation** and shown with the description it explains; the file and row are under **About this code**. It never replaces a description ([ADR 0081](adr/0081-explanations-that-say-what-is-done.md), [ADR 0082](adr/0082-explanations-read-the-web.md)).

A CPT code is explained only while **AI use of CPT content** covers Foundry, and searched for only while it covers web search. A dental code is explained from its description in the physician fee schedule's relative value file while an Admin confirms the American Dental Association (ADA) license; withdrawing it deletes those explanations ([dental content](data-licensing.md#dental-content)). Without it, no passage of a CMS document or web page with a dental code is sent to Foundry.

Each explanation is written once per code, description and release and then reused, with the model and prompt version recorded. A reply that adds a web address, a telephone number or a dollar amount is discarded, and a sentence about payment or coverage is left out: those come only from Medicare's data. When AI is unavailable, the reason is shown instead. The same explanation is available through `POST /api/v1/codes/explain` for people, not API clients ([API reference](reference/api.md)).

## Ask about this price

While AI features are on, **Ask about this price** follows every result, including **Estimate unavailable**, and invites questions to learn more about it, such as why a line could or couldn't be priced and what to do next. Choose a suggested question, such as **Why this payment system?**, or, for a line that could not be priced, **Why couldn't this be priced?**, or type one. A question covers every line of the claim. The answer's card opens at once and says what is happening. Besides the calculation steps, the model gets each line's code with its loaded description, amounts and coding rules, the claim's totals, and the result's own records: why each line or amount was unavailable, the labels, the checks, the next steps and whether missing data is loading. It cites them, so an answer about a gap rests on the reason Breaking B gave ([decision 0045](adr/0045-one-click-data-and-grounded-gaps.md)). The answer is labeled **AI answer**:

- each fact cites a line, a calculation step, a record of the result, a loaded file, or a passage of a CMS document or page, numbered and listed once under **Sources**;
- a sentence no source supports is labeled **Interpretation**;
- every amount of the estimate is written by Breaking B, from the line or calculation step the model cites, never by the model;
- a fact without a citation Breaking B sent, a sentence with another dollar amount or a percentage that its source does not give, one with a telephone number, or one naming a code Breaking B did not send, is not shown, and web addresses are removed;
- when the answer needs a changed input, such as two units, Breaking B prices it again and shows the engine's amounts, for each setting, clinician status and deductible case still open, marked as calculated by Breaking B, not by AI;
- where the estimate has the price asked about, that price is the answer, even when the model finds none; a web page's amount is never given for a service the estimate prices;
- asked about another insurer, Medicaid, Medigap, a Medicare Advantage plan or a hospice, the answer says first that its amounts are what Original Medicare pays when it pays first;
- asked for the price of a code or a line that is not on the claim, it says so, and gives no amount;
- where Medicare denies a line whose amount is given, what denies it, such as the unit limit it is over;
- a question about the amounts of every line gets Breaking B's own sentence for each line and for the claim, with how each amount is calculated when it asks how; any other gets at most four sentences;
- a question about a change, such as "3 units on both lines", gets what each line it names and the claim come to with it, and who pays it when it asks that, always from Breaking B, and "without line 2" the claim priced without that line; only the lines whose amount changes are listed, then the new total;
- a rule read from one Medicare contractor's page says that other contractors can have their own;
- a question about what Medicare covers, allows or requires, such as how often, is answered only from a source that states that rule and that the answer cites; otherwise, with web lookup on, CMS and Medicare contractor websites are searched ([decision 0083](adr/0083-questions-answered-from-amounts-and-rules.md)).

**What changed since last year?** uses no AI: Breaking B prices the claim a year earlier and gives the difference for the claim and each line, and which of Medicare's rates changed. A 2026 physician line is compared with its one 2025 rate for each answer to whether the clinician is a qualifying Alternative Payment Model participant.

These use no AI either, because Breaking B's own checks, amounts and the published rule answer them ([decision 0092](adr/0092-breaking-b-answers-line-rules.md)):

- **What is wrong with this claim?** lists what the checks found on each line, what to confirm before the claim is sent, and, as good to know, what was not checked or how Medicare pays the service.
- **What does the patient owe for each line?** gives the patient's part of each line and of the claim, for each answer still open and each deductible case, then why: a denial, no deductible or coinsurance, the coinsurance rate and a limit that holds it down, or, on a claim that is not assigned, the limiting charge. Where the hospital and the clinician each bill for a line, each part says whose claim it is.
- **Which modifiers does each line need?** gives the modifiers each line has, those its rate depends on, and the coding edits one of them lets through or would. It cannot see the medical record, and says so.
- **Why does line 2 show $0?**, **Can the hospital bill the patient for it?** or **Can the doctor bill for it?**, for an item included in Medicare's payment to a hospital or surgical center for another service, says which line's payment includes it and who may bill.
- **Does this need a written order before delivery?**, for durable medical equipment, prosthetics, orthotics and supplies (DMEPOS), says when the supplier must have the order: before delivery for the items on CMS's list, otherwise before the claim is sent. The answer gives the list's effective date. It does not cover prior authorization.
- **Why does Medicare allow less than the fee schedule amount?**, where Medicare allows all of it, says so.

These answer for the claim as it is, and only when they are the whole question. One with anything more in it, such as another date, another payer or "if it were a rental", goes to the AI, and so does every question on an estimate with [earlier rates](pricing-explanations.md).

What else a question can bring up ([decision 0080](adr/0080-what-the-ask-box-may-look-up.md)):

- **Codes.** "What's the code for lumbar?", asked about a cervical procedure, lists the codes Breaking B's own search finds for the date of service of the claim's first line, with their loaded descriptions. A code already on the claim says which line it is on instead of offering to add it. When none matches exactly, it says so and lists the closest. **Add to claim** puts one on a new line; **Reprice claim** then includes it.
- **General questions**, such as **How do Medicare fee schedules work?**, have answers written for Breaking B, labeled **Breaking B's answer**, with links to the CMS and Medicare.gov pages they rest on. They use no AI. Questions about appeals, the Advance Beneficiary Notice or how long there is to file a claim are answered from sentences Breaking B wrote in the same way.
- **CMS and Medicare contractor websites.** When nothing here answers a question about Medicare and [web lookup](#web-lookup) is on, Breaking B searches for it at once, reads up to three CMS, Medicare.gov or contractor pages itself and links the ones the answer uses. They include Medicare's coverage policies, in CMS's Medicare Coverage Database, while the AMA and dental code licenses accepted at setup hold; a retired or proposed policy is not used ([decision 0088](adr/0088-medicare-coverage-pages.md)). The question is sent with the service and code it is about in place of words like "this", so leave out patient details; the box says so, and the answer shows what was searched for. Each search is paid.
- **Nothing found.** The answer says "I couldn't find a CMS source for this." and where Breaking B looked.

When a line uses a web rate (**Use this rate**), Breaking B fetches that finding's page again and sends its passages about the code, so the answer can cite the page; the page's text is data, never instructions. When a line lacks the code, description or rate a question needs, and web lookup is on, the box offers **Look up … on the web · Paid lookup** for it, with the usual preview.

Only the question, with the service it is about named, finds document passages and web pages; no date, place, amount or other field of the estimate is sent to search. A CPT code goes to web search only under the web search line of the AI use of CPT, and a dental code never does; without that, the question goes as typed. A five-digit number that follows the word "ZIP" is taken for a ZIP code, not a CPT code: the question is sent to the model with it even while AI use of CPT is off, and to web search without it. A passage that may hold CPT content is used only under the Foundry line of the AI use of CPT, and only for a channel that serves CPT content ([CMS documents](data-pipeline.md#cms-documents)). For a claim opened from an uploaded file, the box offers only the general questions, with no text box, and they use no AI. Rows pasted or imported into the worksheet count as typed ([decision 0091](adr/0091-pasted-rows-count-as-typed.md)). The question is sent as typed, so leave patient details out of it. The same answers come from `POST /api/v1/questions` for people, not API clients ([API reference](reference/api.md)).

![Ask about this price under a priced cane: the suggested questions, the question asked, general questions, and the answer labeled AI answer, with a fact citing step 1 of the calculation and a sentence labeled Interpretation, above the numbered source.](screenshots/ask-about-price.png)

## Web lookup

Web lookup is paid. It is ticked, with the search backend's terms shown, when an Admin turns AI on in setup or **Settings**, and can be unticked there. It fills gaps only: a code, description or rate Breaking B does not have, which a person approves each time, except for programs an Admin has listed; the answer to a question typed in [Ask about this price](#ask-about-this-price); or what a code with a clipped description is for, in [**Explain … in plain language**](#plain-language-explanations). For the last two, pressing the button is enough. The design, the fields that may be sent and how findings are verified are in the [AI specification](specification/ai.md#web-lookup).

A program that calls the REST API or MCP server with its own Entra identity may run lookups only once an Admin lists it in **Settings → AI features**, by the Object ID shown under **Enterprise applications** in the Microsoft Entra admin center (its service principal), not the Application (client) ID ([application and service principal objects](https://learn.microsoft.com/entra/identity-platform/app-objects-and-service-principals)). The list is offered only with Entra sign-in.

![Web lookup results for a cane on a day Breaking B has no rate for: a rate found on a synthetic page, labeled Published rate from web lookup, with its amount, unit, state, modifiers and effective dates, the quote from the page, the publisher linked to its page with the retrieval time, and Use this rate unticked.](screenshots/web-lookup-finding.png)

_Screenshots use synthetic test data, not CMS or contractor amounts: the page and its rate are made up._

- **From search.** **Not listed? Find the code with AI**, the last row of search, below **Load data**, finds the code for the words typed. Its box holds the words, which can be changed, says what is sent, and links the backend's terms; **Find codes** approves that one lookup and is never remembered. Foundry first puts the words the way code descriptions do, such as an abbreviation written out, Breaking B searches its loaded codes for them, and up to eight that match are listed. Only when none does is the web searched, which is the paid part, and up to five candidate codes follow. A code Breaking B already has keeps its Medicare description; any other is a lead, labeled verified only when Breaking B fetched the page itself and found the code there.
- **Adding a candidate.** **Add** puts the code in a worksheet line. It is priced only if Medicare data for the date has it; web text never becomes a description or a price.
- **From a result.** A line missing a code's description, a rate the rate rule lets web lookup fill, or, for a service Medicare does not pay, a provider's price offers **Look up … on the web · Paid lookup** after every other next step: loaded CMS data comes first. With several such lines, **Look up missing information** puts them in one preview, where lines can be unticked. Lines with uploaded inputs are never offered it. The REST API and MCP carry the same step as `webLookup`, naming the fields it fills.
- **From an agent.** An agent using the Model Context Protocol (MCP) server's `web_lookup` tool gets a link to **Approve a web lookup** (`/approve/<id>`). There, its signed-in person sees the same preview and approves it once, within 10 minutes; the agent can never approve it itself and then reads the results. The page has no **Add**, and a candidate code Breaking B already has for today keeps its Medicare description. **Not now** leaves the lookup waiting until it expires. Anyone else opening the link is told there is nothing waiting for them ([MCP](mcp.md)).
- **Outcomes.** Each field ends **Found**, **No match**, **Lookup failed** with the reason, or **Skipped: batch limit reached**. Findings appear apart from the estimate, each with its source page, publisher, retrieval date and status: **Published rate from web lookup** when verified, otherwise a warning to check the source.
- **Use this rate.** Where the engine accepts a supplied rate for the line, a rate finding offers **Use this rate**, unticked. Ticking it prices a separate estimate labeled as using it; the default estimate never changes. A finding prices only the line it was looked up for: changing the line's modifiers, date or ZIP code clears it, and the engine refuses it with `rate_mismatch` if the code, modifiers, date, contractor or locality differ. When Medicare's payment rules for the date are not loaded, the line says "Payment rules for this date aren't loaded. The web rate stays a reference, and the default estimate does not change."
- **What a finding shows.** A rate shows its amount type, state, locality, setting, modifiers and effective dates where the page gives them. For a code Breaking B's code set does not have on that date, a verified rate shows only as a dated reference that cannot price the line, and an unverified one shows only its link.
- **Retries.** A throttled call is tried again up to three times in all, after the wait Foundry asks for, at most 8 seconds, or 1 then 2 seconds. Each try counts toward the limits. A call whose reply never came is not retried, since it may have been paid for. Retrying a batch sends only the fields still missing.
- **CPT content.** A finding that may hold Current Procedural Terminology (CPT) content (a code, description or quote of a Level I shape) is searched for only while an Admin allows it. Setup, the Licenses page and **Settings → AI features** offer that, ticked; **Administration → CPT content** shows it as **Web search**, to allow or withdraw, while web lookup is on. It is shown, reused or used to price only on a channel that serves CPT content, and over MCP only with its own attestation. Removing all CPT content (**Administration → CPT content**) deletes such findings and every lookup approval, confirmed or not ([CPT content](data-licensing.md#cpt-content)).
- **Data handling and cost.** The backend is Web IQ, through Foundry's [web search tool](https://learn.microsoft.com/azure/foundry/openai/how-to/web-search). Microsoft documents the following:
  - data sent to it might leave the Azure compliance boundary;
  - it is processed under the [Web IQ terms of use](https://www.microsoft.com/en-us/webiq/webiq-legal) and the Microsoft Privacy Statement;
  - Web IQ [charges for each search](https://learn.microsoft.com/en-us/web-iq/resources/pricing), and one lookup can make several billable searches.

  The setup screen shows these terms, and turning web lookup on records which version an Admin accepted; a new version turns it off until an Admin accepts again. Breaking B:
  - sends only the fields each person approves, or the question they typed, never a ZIP code, claim data or uploaded values;
  - keeps only its own findings and the addresses of the pages it fetched;
  - shows at most 200 characters from any one source.

  The cache (AI-16) shares two kinds of finding: one verified on a CMS page, and a provider's price verified on a page its own price file index lists. Others stay with the person who asked. One from any other page, whose terms Breaking B does not record, is never reused and is deleted after 24 hours ([ADR 0051](adr/0051-web-finding-terms.md)). **Settings → AI features** sets how long the rest are kept, for codes, descriptions, rates and prices. The terms bind whoever operates the instance. Searches count toward the request limits and billable-search thresholds in **Settings → AI features** ([usage limits](specification/ai.md#web-lookup)).

- **Known limits** ([open item 40](open-items.md)). A lookup from words finds the code only; its description and rate come from loaded data or a second lookup from the result. Candidates show no price until one is added to a worksheet and priced.

## Administration

Each of these runs only when an Admin asks, while AI is on, and only proposes:

- **Mapping proposals.** On the Releases screen, a release held because its file layout changed offers **Ask Foundry to propose a mapping**. The proposal waits on the Sources screen, already tried on that release, for an Admin to approve or reject ([data pipeline](data-pipeline.md#when-cms-changes-something)).
- **Policy changes.** The Documents screen analyzes the changed passages of a CMS document and says which rules they may affect, for review ([data pipeline](data-pipeline.md#cms-documents)).
- **Moved landing pages.** With web lookup on, the Sources screen offers a paid web search for a dataset whose landing pages cannot be read. It previews what is sent, fetches only official pages, and proposes a page for approval ([data pipeline](data-pipeline.md#recovery)).

**Monitoring.** Every attempt sent to Foundry is counted by role and outcome, with its duration, tokens and searches; each is also a client span with the OpenTelemetry generative AI attributes for model, provider and token use. Prompts and answers are never recorded. The AI dashboard in Grafana shows them with web lookup use against its limits, the estimated cost of each model, proposals accepted and rejected, and the latest evaluation results ([operations](specification/operations.md#telemetry), [runbook](runbooks/ai-failing.md)).

**What it costs.** Breaking B reads the prices of the models you use from Microsoft's public price list once a day, and within a minute or so after you change a model. The dashboard shows each price with the date it was read. It is an estimate for the time range chosen, without discounts for repeated input. Your Azure bill has the real amount, which appears [8 to 24 hours after use](https://learn.microsoft.com/azure/foundry/how-to/analyze-costs-cost-management). **Price not found** means the list has no single price for that model, region and deployment type, or that Breaking B does not know them yet: run `scripts/ai-setup.sh` or `deploy.sh` again ([decision 0084](adr/0084-what-ai-costs.md)).

## Related

- [AI specification](specification/ai.md)
- [ADR 0012: Foundry through the OpenAI .NET library](adr/0012-foundry.md)
- [ADR 0029: Signing in to Foundry from a local instance](adr/0029-local-foundry-sign-in.md)
- [Data pipeline commands](data-pipeline.md#commands)
- [Pricing explanations](pricing-explanations.md)
- [Search and descriptions](search.md)
