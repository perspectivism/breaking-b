# AI features

Breaking B uses Microsoft Foundry to explain results, search by meaning, propose data adaptations and, when an Admin turns it on, look up missing codes and published rates on the web. Artificial intelligence (AI) never calculates a price. How each feature works, and what is sent to Foundry, is in the [AI specification](specification/ai.md).

## Contents

- [Local setup](#local-setup)
- [Plain-language explanations](#plain-language-explanations)
- [Ask about this price](#ask-about-this-price)
- [Related](#related)

## Local setup

`scripts/ai-setup.sh` connects a local instance (Docker Compose, including the dev container) to your own Foundry resource ([ADR 0029](adr/0029-local-foundry-sign-in.md)). Azure deployments get Foundry from `deploy.sh` instead. Nothing it writes holds a key or token.

**Needs:** the Azure command-line interface (CLI) signed in as an account that can create resources and assign roles (Owner, or Contributor with User Access Administrator), `jq`, Docker Compose for the check, and a second account or service principal for the instance to use: the **runtime identity**.

```sh
az login --use-device-code
scripts/ai-setup.sh --runtime-object-id 00000000-0000-0000-0000-000000000000
```

The script:

1. Checks the Azure sign-in.
2. Asks for the resource group, region and Foundry resource (Enter accepts each default), and a model for each role from `data/ai/models.json`, or an existing deployment of yours. It checks that each model is offered in the region and that the quota has room for it, and that your account may assign roles, then shows what it will create and asks before changing anything.
3. Creates the resource group and Foundry resource, tagged `managed-by=breaking-b`, unless you named existing ones.
4. Deploys each role's model (10 thousand tokens per minute each unless `--capacity` says otherwise).
5. Gives the runtime identity the Foundry User role on that one resource, and nothing else. It refuses your own account as the runtime identity.
6. Writes the endpoint, deployment and model names and the runtime identity's object ID to `.env`.
7. Starts the app container and runs `ai check` in it. The first time, it runs `ai sign-in`: open the address it prints, enter the code, and sign in **as the runtime identity**. It ends with `AI: available`, or says what failed. A role whose new deployment fails keeps the deployment it had.

Then an Admin turns AI on in **Settings → AI**. Until then, `ai check` is the only call the instance makes.

Options, also settable as `BREAKINGB_*` environment variables or in `ai-setup.env` (flags win, then the environment, then the file, then a prompt):

| Option | Use |
| --- | --- |
| `--<role>-deployment NAME` | Use your existing deployment for `explanations`, `embeddings` or `proposals` |
| `--<role>-model ID[@VERSION]` | Deploy another model for the role; it shows as _compatible_ until evaluated |
| `--client-id`, `--tenant-id` | Sign in through a public client your tenant registered, if it blocks the default one |
| `--max-output-tokens`, `--batch-requests`, `--daily-requests`, `--batch-searches`, `--daily-searches` | First-install usage limits; kept only if no Admin has saved AI settings |
| `--remove` | Delete what earlier runs created, the sign-in and its volume, and the `.env` settings |
| `--skip-check` | Stop after step 6 and print the commands to run later |
| `--yes` | Ask nothing; use defaults |

`scripts/ai-setup.sh --help` lists the rest.

**What the instance can do.** The sign-in is kept unencrypted in the `foundry-sign-in` Docker volume, readable by the app user and by anyone who can read Docker's volumes on the host. The instance can do whatever the signed-in account can do in Foundry: with the runtime identity, only call models on that one resource. If you sign in with a broader account, the instance has that account's access. `ai check` prints the signed-in object ID and fails when it is not the runtime identity's.

**Document attack detection.** Prompt Shields checks user prompts by default. Turn on document attack detection in the Foundry portal: **Guardrails → Create guardrail → Document attack**, action **Block**, then assign the guardrail to the three deployments. The script prints this step; it does not set it (see [open items](open-items.md)).

**When it stops working.** `Sign in to Foundry again` means the sign-in expired or was revoked: run `docker compose exec app dotnet BreakingB.Worker.dll ai sign-in`. Pricing works without AI. Tenants that block device-code sign-in cannot use AI on a local instance.

## Plain-language explanations

On the worksheet, **Explain in plain language** sits beside a line's description while AI features are on and a Foundry resource is connected. Foundry rewrites the loaded Centers for Medicare & Medicaid Services (CMS) description in plain words; the result is labeled **AI explanation** and shown with the description it explains and that description's source. It never replaces a description.

Each explanation is written once per code, description and release and then reused, with the model and prompt version recorded. A reply that adds a web address or a dollar amount is discarded. When AI is unavailable, the reason is shown instead. The same explanation is available through `POST /api/v1/codes/explain` for people, not API clients ([API reference](reference/api.md)).

## Ask about this price

While AI features are on, **Ask about this price** follows a priced estimate. Choose a suggested question, such as **Why this payment system?**, or type one, and pick the line when there are several. The answer is labeled **AI answer**:

- each fact cites a calculation step, a loaded file or a CMS document passage, numbered and listed under **Sources**;
- a sentence no source supports is labeled **Interpretation**;
- a fact without a citation Breaking B sent, or any sentence with a dollar amount the calculation did not produce, is not shown, and web addresses are removed;
- when the answer needs a changed input, such as two units, Breaking B prices it again and shows the engine's amounts, marked as calculated by Breaking B, not by AI.

Only the question finds document passages; nothing from the estimate is sent to search. When any input came from an upload or **Paste rows**, the box offers only general questions, such as **How do Medicare fee schedules work?**, with no text box, and nothing from the estimate is sent. The same answers come from `POST /api/v1/questions` for people, not API clients ([API reference](reference/api.md)).

## Related

- [AI specification](specification/ai.md)
- [ADR 0012: Foundry through the OpenAI .NET library](adr/0012-foundry.md)
- [ADR 0029: Signing in to Foundry from a local instance](adr/0029-local-foundry-sign-in.md)
- [Data pipeline commands](data-pipeline.md#commands)
- [Pricing explanations](pricing-explanations.md)
- [Search and descriptions](search.md)
