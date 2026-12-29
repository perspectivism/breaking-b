# AI failing

**Alert** `AiFailing`, warning: for 15 minutes, over half of the requests `api` made to Microsoft Foundry have failed. Requests from `worker` and `ingest` runs show on the **AI** dashboard's hourly panels. This is also the procedure for running while Foundry is unavailable (OBS-06).

Abbreviations: artificial intelligence (AI).

## What it means

Pricing does not depend on AI and is unaffected. While Foundry fails, users get no explanations, answers or web lookups, and search uses text matching alone. Breaking B backs off and tries again.

## Check

[Reaching the cluster](README.md#reaching-the-cluster) covers access for the `kubectl` commands.

1. The **AI** dashboard: requests by role and outcome. `throttled` is Foundry's rate limit; `refused` is a rejected request, often sign-in or a deployment that does not exist; `failed` is an answer cut off at the output token limit; `unknown` is anything else.
2. **Status** in administration: a sign-in warning means no one is signed in to Foundry.
3. `kubectl exec deployment/<api deployment> -n breaking-b -- dotnet BreakingB.Worker.dll ai check` reports each role's deployment as the pod's identity sees it, with Foundry's status, code and message where it fails. It does not try a web search.
4. Azure status and the Foundry resource's quotas in the Azure portal.

## Fix

- Throttled: raise the deployment's quota in Foundry, or lower the AI limits on **Settings**.
- Refused: on a local instance, run `ai-setup.sh` again with the right `--<role>-deployment` (or its environment variable or configuration file entry, [AI features](../ai-features.md#local-setup)); on Azure, run `deploy.sh` again, with `--<role>-model` to deploy another model for the role. Or fix the identity's role on the Foundry resource. Deployment names are not on **Settings**.
- Cut off: raise the output tokens on **Settings**. The limit includes the model's reasoning.
- Web search refused while `ai check` passes: Foundry's web search tool may be turned off for the subscription.
- Foundry down: nothing; features return when it does. To stop the attempts, turn AI off on **Settings**.

## Related

- [AI features](../ai-features.md)
- [Runbooks](README.md)
