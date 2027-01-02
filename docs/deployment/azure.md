# Deploy to Azure

The primary way to run Breaking B for an organization: one command creates everything in an Azure subscription, with Microsoft Entra ID sign-in, a database on a private network and no stored secrets (DEP-01 to DEP-08).

Abbreviations: application programming interface (API), artificial intelligence (AI), continuous integration (CI).

## Contents

- [What it creates](#what-it-creates)
- [Prerequisites](#prerequisites)
- [Steps](#steps)
- [What you get](#what-you-get)
- [Who can open Grafana](#who-can-open-grafana)
- [Let Breaking B list its role holders](#let-breaking-b-list-its-role-holders)
- [If the run stops partway](#if-the-run-stops-partway)
- [Run it again or change settings](#run-it-again-or-change-settings)
- [Deploy from GitHub Actions](#deploy-from-github-actions)
- [Remove it](#remove-it)
- [Troubleshooting](#troubleshooting)
- [Related](#related)

## What it creates

In one resource group (`rg-breaking-b` by default): an Azure Kubernetes Service (AKS) cluster with the application routing Gateway API, Azure Database for PostgreSQL flexible server (private, Entra sign-in only), a storage account for the archive of downloaded Centers for Medicare & Medicaid Services (CMS) files, a Key Vault for the gateway's certificate, managed identities, Prometheus and Grafana in the cluster and, with AI features on, a Microsoft Foundry resource with its model deployments. Outside the group: the Entra app registrations for sign-in, the Model Context Protocol (MCP) server and Grafana, and the cluster's nodes, in a resource group Azure makes for them. A budget alert is made on the subscription, counting both groups, or on the first group alone when you may not create budgets on the subscription. Flux in the cluster installs the release's Helm chart. The Key Vault, the storage account and the Foundry resource have public addresses and answer only identities in your Entra tenant that hold a role on them ([accepted risks](../security/threat-model.md#accepted-risks)). The [deployment design](../specification/deployment.md) lists each resource, identity and network path; [costs](../specification/costs.md) explains the estimates.

Two security features are off by default for their cost (SEC-15): `--defender on` turns on Microsoft Defender for Cloud threat protection for the database server, and `--audit-logs on` records schema and role changes with `pgaudit` in the server's logs, kept 7 days (`az postgres flexible-server server-logs list` and `download`). Turning audit logs on or off restarts the database server once. Turning either off sets it back: `deploy.sh` writes both settings on every run. Neither records the data the application stores. [Costs](../specification/costs.md#optional-security-features) explains what each costs.

## Prerequisites

- A published Breaking B release: the steps download its `deploy.sh`, which deploys its image and Helm chart. To publish one from your own repository, push to `main`, let CI pass, approve the release-please pull request's CI runs and merge it once they pass, and wait for the release workflow to publish the image, the Helm chart and the release assets ([Releases](../development.md#releases)). A release's `deploy.sh` names the repository that published it, so a fork's release installs the fork's chart and accepts only the fork's signature; a `deploy.sh` from a checkout uses the repository the deployment last ran with, else `perspectivism/breaking-b`, unless `--repository` names another.
- An Azure subscription where you can create resources and assign roles: Owner, or Contributor with Role Based Access Control Administrator, on the resource group, and Reader on the subscription. When the resource group does not exist yet, you need those roles on the subscription, or ask an Owner to create the group first. Without Reader, `deploy.sh` cannot check your quota, the node sizes or the resource providers; it says so and goes on, and the deployment stops partway if Azure refuses one. A subscription that has not used a service yet needs its resource provider registered, once, by someone with Contributor or Owner on the subscription; `deploy.sh` gives the commands. AI features need it. Whether its names are free takes more than Reader: Contributor on the subscription, or another role there that allows [Azure's name checks](https://learn.microsoft.com/azure/role-based-access-control/permissions/databases#microsoftdbforpostgresql) (retrieved 2027-01-01). Without that too, the deployment goes on and stops partway if a name is taken; then choose another `--name`. In Entra ID, the right to create app registrations (Application Developer or an administrator role that includes it, unless your tenant lets every user create them).
- For a budget alert that counts the nodes, most of the cost: Contributor on the subscription. Without it, the alert leaves them out and `deploy.sh` says so. A later run by someone who has it makes the alert on the subscription and deletes the one on the group.
- Granting sign-in consent for your organization needs one of the Entra roles AI Administrator, Application Administrator, Cloud Application Administrator, Global Administrator or Privileged Role Administrator; without one, `deploy.sh` skips the consent and lists it under what needs attention (`--skip-consent` does the same on purpose). Nobody can sign in until an administrator grants it: Breaking B requires assignment, and Entra allows no user consent to such an application ([Manage access to an application](https://learn.microsoft.com/entra/identity/enterprise-apps/what-is-access-management), retrieved 2026-12-18).
- A hostname people will use, such as `breaking-b.example.com`, and one for Grafana (`--grafana-hostname`, by default `breaking-b-grafana.example.com`, or `grafana.<hostname>` when nothing shows that the domain above the hostname is yours, as with `example.co.uk`; `none` leaves Grafana out). Both need an address record: `deploy.sh` writes them in an Azure Domain Name System (DNS) zone you name with `--dns-zone`, for which you need DNS Zone Contributor on the zone, or you add them at your DNS provider. Nothing in the deployment has access to the zone.
- To see the gateway's address, which those records hold: the Reader role on the cluster's node resource group. AKS creates that group, so a role on the deployment's own group does not reach it; one on the subscription does. Without it, everything is deployed, and the summary says that the address could not be read and names the group.
- For interactive sign-in from MCP clients, that hostname on a domain verified in your Entra tenant, or a subdomain of one. `deploy.sh` checks; without it, everything else works and the summary warns that MCP clients cannot sign in interactively ([ADR 0011](../adr/0011-sign-in.md)).
- A certificate for both hostnames, as a Personal Information Exchange (PFX) or Privacy-Enhanced Mail (PEM) file ([`--certificate-file`](#the-certificate-file)), or later in the Key Vault ([ADR 0031](../adr/0031-gateway-certificate.md), an architecture decision record). One for `*.example.com` covers both default names.
- **A terminal of your own** (recommended): Linux, macOS, or Windows Subsystem for Linux (WSL) on Windows, with bash 5 or later, the Azure command-line interface (CLI) 2.73.0 or later, jq and curl. macOS ships bash 3.2: install a current one with `brew install bash`. Nothing else: no Docker, editor or copy of the repository. `deploy.sh` checks all of them first and lists everything missing at once, with the command that installs it on macOS (Homebrew) or Debian and Ubuntu, WSL's default. Git Bash on Windows does not work: it turns Azure resource IDs into Windows paths. Only a `deploy.sh` run from a checkout of the repository also needs Bicep 0.36.1 or later (`az bicep upgrade`); a release's carries its template already built. The two versions are the minimums for the template's Microsoft Graph resources ([Microsoft Graph Bicep tools](https://learn.microsoft.com/graph/templates/bicep/quickstart-install-bicep-tools), retrieved 2026-12-11).
- **Or Azure Cloud Shell** (Bash), which has every tool and needs nothing installed, with two limits. It ends a session after 20 minutes without typing ([Cloud Shell FAQ](https://learn.microsoft.com/azure/cloud-shell/faq-troubleshooting#is-there-a-time-limit-for-cloud-shell-sessions), retrieved 2026-12-21), and a deployment runs longer, so the run may stop before its last steps: [If the run stops partway](#if-the-run-stops-partway) finishes it. And a certificate file you upload there, private key included, stays in Cloud Shell's file share until you delete it, when Cloud Shell uses a storage account.
- The Admins, Users and readers lists name users or groups by sign-in name, object ID, or a display name that only one of them has; `deploy.sh` stops and lists the matches when a display name is shared. After the deployment, `deploy.sh` gives each Admins or Users group its app role. Assigning a group to an application needs Microsoft Entra ID P1 or P2: if an assignment fails, `deploy.sh` says so and lists the group under what needs attention, and the rest of the deployment stands. Reader groups need no license; they get a database login.

## Steps

1. Open a terminal and sign in with `az login`, or open Azure Cloud Shell in Bash.
2. Run the release's script, pinned to a release (replace `<version>`):

   ```bash
   curl -fsSL https://github.com/perspectivism/breaking-b/releases/download/v<version>/deploy.sh | bash
   ```

   Or download, read, then run it; keep the file, in case the run has to be finished later:

   ```bash
   curl -fsSLO https://github.com/perspectivism/breaking-b/releases/download/v<version>/deploy.sh
   less deploy.sh
   bash deploy.sh
   ```

3. Answer the questions; press Enter to accept a default. Only the hostname has none. Every answer can be given instead as a flag, a `BREAKINGB_*` environment variable or a line in `deploy.env` (copy `deploy.env.example`); flags win, then the environment, then the file. [Deploy flags](../reference/deploy-flags.md) lists every option.
4. Read the preflight results. `deploy.sh` checks tool versions, provider registrations, that the region offers AKS, PostgreSQL 18 and the chosen models, virtual CPU (vCPU) and model quota, name availability (including soft-deleted Key Vault and Foundry resources) and your permissions. Each failure says how to fix it. When a model cannot be used, it lists those that can and asks for another, or with `--yes` stops and prints the command to run next.
5. Read the plan and the estimated monthly cost, and confirm. Use `--what-if` first to see the plan without deploying; when the resource group already exists, Azure's own preview of each change follows.
6. Wait. Before the deployment starts, `deploy.sh` prints the command that finishes the run if the terminal closes. The deployment takes a while; then `deploy.sh` imports the certificate if you gave one, waits for Flux to install the release, and prints the summary.
7. Add the address records if `deploy.sh` says so, then open the app and finish [first-run setup](first-run.md).

For an unattended run, pass every answer and `--yes`:

```bash
bash deploy.sh --yes --hostname breaking-b.example.com --size small --admins jane@example.com
```

On a terminal the scripts print in color; set `NO_COLOR=1` for plain text. Files and pipes always get plain text.

### The certificate file

`--certificate-file` takes one file that holds the certificate, its chain and the private key:

- **PEM:** many issuers give the certificate and the key as separate files. Join them, the certificate first: `cat certificate.pem private-key.pem > breaking-b.pem`. The key must be in Public-Key Cryptography Standards (PKCS) #8 form without a password, which starts with `BEGIN PRIVATE KEY`; `openssl pkcs8 -topk8 -nocrypt -in private-key.pem -out new-key.pem` converts one that is not.
- **PFX:** without a password. `deploy.sh` has no option for one; import such a file yourself after the deployment, with the command the summary shows and `--password`.

`deploy.sh` checks the file, and that it is for both hostnames, before it creates anything. The [formats](https://learn.microsoft.com/azure/key-vault/certificates/certificate-scenarios#formats-of-import-we-support) are Azure Key Vault's (retrieved 2026-12-29). Keep the file out of the repository. To renew, see the [certificate runbook](../runbooks/certificate.md).

## What you get

The summary, in this order (DEP-06), also saved as `~/breaking-b-<deployment ID>.txt` on the machine that ran `deploy.sh`:

1. **Addresses:** the app, the API (`/api/v1`), the MCP endpoint (`/mcp`) with the client ID people enter in their MCP client ([connecting](../mcp.md#connecting)); the web app's **AI assistants** page shows both, all at `https://<hostname>`; and Grafana, at its own hostname.
2. **Sign-in:** how many of the Admins and Users you named hold their role, and where to add or remove people (the app registration's **Users and groups** page in the Entra admin center). Grafana has [a list of its own](#who-can-open-grafana).
3. **First data load:** in progress; watch it on the **Status** page.

   ![The Status page: what needs attention, including a release in use that changed far more than usual, when Medicare was last checked for new files with the Check for new files now button, then a row each for what you can price, open with the dates of service each payment system can price, Medicare files, AI, tools and addresses, and bulk jobs and the Admin role, closed with their answers.](../screenshots/admin-status.png)

4. **Next step:** [first-run setup](first-run.md).
5. **Deployment details:** subscription, resource group, region, size, the release with what Flux reports for it, name prefix (the `--name` to run `deploy.sh` with again) and deployment ID.
6. **Cost and control:** estimated monthly cost, and the commands to stop and start the cluster and to tear down.
7. **Database access:** the [`db-connect.sh`](database-access.md#azure) command.
8. **Needs attention:** for example a certificate not yet in the Key Vault, an address record to add, a group that could not be given its role, consent not granted, role holders Breaking B may not read ([below](#let-breaking-b-list-its-role-holders)), a budget that leaves out the nodes, or a release Flux has not finished installing. With AI on, Prompt Shields needs nothing from you: every model deployment blocks attacks typed in a prompt or hidden in a document ([AI features](../ai-features.md#prompt-shields)).

If every Admin you named is a group and none could be given the role, `deploy.sh` prints the summary and then stops with an error: nobody could finish setup. Give a user the Admin role, or run it again with `--admins` naming one.

Run `deploy.sh --show-endpoints` from any signed-in machine to print it again from the deployment's outputs and tags.

## Who can open Grafana

The person who deployed, and nobody else until you add them, Breaking B's Admins included: Grafana has its own app registration with one role, **Viewer**, which lets a person look at the dashboards and change nothing ([ADR 0087](../adr/0087-less-trust-on-azure.md)). To add or remove people, open **Enterprise applications → Breaking B (\<deployment ID\>) Grafana → Users and groups** in the Entra admin center. A pipeline's identity is no person: after a deployment from GitHub Actions, add the first one there.

An Entra administrator who can manage that application can add anyone, themselves included, as they can for every application in the tenant. To hold administrators to approval and a time limit, use [Privileged Identity Management](https://learn.microsoft.com/entra/id-governance/privileged-identity-management/pim-configure) for their roles.

## Let Breaking B list its role holders

Optional, once per deployment. The **Roles** page, and the [No Admin](../runbooks/no-admin.md) alert and banner, read who holds each role from Microsoft Graph. That needs the `Application.Read.All` application permission, which `deploy.sh` does not give: it lets the web app's identity read every app registration and enterprise application in your tenant, though change none. Without it the Roles page lists nobody and the alert can never fire; nothing else is affected.

Someone with at least the Privileged Role Administrator role in Entra gives it, in a terminal signed in with `az login` or in Azure Cloud Shell (Bash):

```bash
api=$(az identity show -g rg-breaking-b -n id-<name prefix>-api --query principalId -o tsv)
graph=$(az ad sp show --id 00000003-0000-0000-c000-000000000000 --query id -o tsv)
az rest --method post --url "https://graph.microsoft.com/v1.0/servicePrincipals/$api/appRoleAssignments" \
  --body "{\"principalId\": \"$api\", \"resourceId\": \"$graph\", \"appRoleId\": \"9a5d68dd-52b0-4cc2-bd40-abcf44ac3a30\"}"
```

The name prefix is in the summary's deployment details. The first ID is Microsoft Graph's own, the same in every tenant; the last is the permission's ([permissions reference](https://learn.microsoft.com/graph/permissions-reference#applicationreadall)). Azure caches tokens, so the change [can take a while](https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/how-to-assign-app-role-managed-identity) to reach the app (pages retrieved 2026-12-18). `deploy.sh --show-endpoints` stops listing it under **Needs attention** once it is given. To take it back, remove the permission under **Enterprise apps**, the identity `id-<name prefix>-api`, **Permissions**; tearing down the deployment removes it with the identity.

## If the run stops partway

If the terminal closes, or Cloud Shell ends the session, while the deployment runs, Azure carries on with it. Only the steps after it are left: giving any Admin and User groups you named their roles, giving you access for [`db-connect.sh`](database-access.md), importing the certificate, waiting for Flux and printing the summary. To finish:

1. Wait until the resource group's **Deployments** page in the Azure portal shows `breaking-b-<deployment ID>` as **Succeeded**. If it shows **Failed**, see [Troubleshooting](#troubleshooting).
2. Run the command `deploy.sh` printed before the deployment started, with the same release's `deploy.sh` (download it again if you have to):

   ```bash
   bash deploy.sh --after-deployment --subscription <subscription ID> --resource-group rg-breaking-b --deployment-id <deployment ID>
   ```

   Add `--certificate-file` with the same file if you gave one. Run before the deployment has finished, it says to wait and changes nothing.

## Run it again or change settings

Running `deploy.sh` again with the same resource group updates the deployment in it in place, starting from the settings it last ran with; the database and its data stay. When the group holds several deployments, it stops and lists them: say which with `--name`. A new `--name` creates another. Optional settings are cleared with `none`: `--dns-zone none` leaves the address records to you, `--grafana-hostname none` removes Grafana from the cluster (its app registration stays, with its list of people, until teardown), and `--api-server-cidrs none` closes the cluster's API server to outside addresses. [Upgrade](upgrade.md) covers moving to a new release.

`deploy.sh` adds access and never removes it: the Admins, Users and readers you name are granted their access, and anyone granted it earlier, by an earlier run or in the Entra admin center, keeps it when a later run leaves them out. Each person who runs `deploy.sh` also gets access of their own, which a later run by someone else leaves in place. To take access away:

- **Admin or User:** remove the assignment on **Enterprise applications → Breaking B (\<deployment ID\>) → Users and groups** in the Entra admin center. Disabling a person's Entra account also ends their sign-in.
- **Database reader:** add yourself as a Microsoft Entra administrator on the server's **Authentication** page in the Azure portal, connect, run `DROP ROLE "<name>";`, then remove yourself ([drop a Microsoft Entra role](https://learn.microsoft.com/azure/postgresql/security/security-manage-entra-users#drop-a-role-with-a-microsoft-entra-principal-name), retrieved 2026-12-18). Removing someone from a group you named as a reader also ends their access.
- **Someone who deployed before:** in the Azure portal, under **Access control (IAM)**, remove **Azure Kubernetes Service RBAC Writer** on the cluster's `breaking-b` namespace (`az role assignment delete --assignee <person> --scope <cluster resource ID>/namespaces/breaking-b`; it is full control of the database) and **Key Vault Certificates Officer** on the Key Vault. In the Entra admin center, take them off Grafana's [list of people](#who-can-open-grafana) and, if they are no Admin any more, off Breaking B's.

The release's `deploy.sh` also names the commit its tag pointed to when it was released, and Flux reads its manifests at that commit and installs the chart by the digest `deploy.sh` carries, so moving either tag later changes nothing in your cluster. A `deploy.sh` from a checkout, or `--release` naming another release, uses the tags. The chart and the image digest are one release, so naming another release also needs its digest (`--image-digest`, under **Container image** in that release's notes), unless the deployment last ran with that release.

If the resource group holds a resource with one of the deployment's names that does not carry its deployment ID, `deploy.sh` stops before changing anything. A run that stopped partway is retried the same way: whatever it created carries the deployment ID, so the rerun updates it. An update also counts the nodes and model capacity the deployment already holds as available to it, so it needs no extra quota. `--subscription` applies to the run only; the Azure CLI's own default is set back when it ends. After a change of zone or hostname, delete the old A record yourself, since it still points at this deployment; only the summary of that run names it. With `--dns-zone none` and the same hostnames, keep the records: they are still needed, though `deploy.sh` no longer updates them. `teardown.sh` removes this deployment's address from every record `deploy.sh` wrote, in zones given up since too. `--size` moves an existing deployment between `standard` and `large`. To or from `small`, whose machines differ, the machines are [changed first](upgrade.md#changing-the-machines). `--zone-redundant` stays as it was, since Azure cannot spread a node pool that exists.

Each `api` and `worker` pod may use 3 GiB of memory, room for four sets of Medicare's data: the one in use, a newer one being read, and two earlier ones someone asked for. As more years are loaded a set grows; when a pod's log says `OutOfMemoryException`, raise it with `--app-memory` (at most 5 GiB with `small` and 11 with the others, about 70 percent of a node's memory, a margin Breaking B chose: AKS [keeps up to a quarter](https://learn.microsoft.com/azure/aks/node-resource-reservations) (retrieved 2026-12-31), and the other pods need some; [runbook](../runbooks/crash-loop.md#out-of-memory)).

## Deploy from GitHub Actions

`.github/workflows/deploy.yml` runs a release's `deploy.sh` from GitHub Actions, by hand only (CI-05). It signs in to Azure with GitHub's OpenID Connect (OIDC) federation, so nothing secret is stored, and checks the script against the release's checksums and attestation before running it. To set it up in your copy of the repository:

1. Create an Entra application, or a user-assigned managed identity, with the roles [Prerequisites](#prerequisites) lists for the person deploying, and the **Directory Readers** role in Entra ID. A person can look up people and groups without it; an application [cannot](https://learn.microsoft.com/azure/role-based-access-control/troubleshooting) (retrieved 2026-12-31), and `deploy.sh` stops at the first name it has to look up.
2. Add a federated credential to it with the issuer `https://token.actions.githubusercontent.com`, the audience `api://AzureADTokenExchange` and the subject GitHub sends for jobs in the `azure` environment, so only those jobs can use it ([Deploy to Azure App Service by using GitHub Actions](https://learn.microsoft.com/azure/app-service/deploy-github-actions#manually-set-up-a-github-actions-workflow), retrieved 2026-12-11). With GitHub's legacy subject format that is `repo:<owner>/<repository>:environment:azure`. Repositories created after July 15, 2026, and older ones renamed, transferred or opted in since, use the immutable format, which adds the owner's and the repository's IDs (`repo:<owner>@<owner ID>/<repository>@<repository ID>:...`) ([OpenID Connect reference](https://docs.github.com/en/actions/reference/security/oidc#immutable-subject-claims), retrieved 2026-12-18). That page shows no environment example for the immutable format, so read the subject your repository sends before you create the credential: run the `github/actions-oidc-debugger` action it names in a job in the `azure` environment.
3. In GitHub, create the environment `azure` with required reviewers, set its **Deployment branches and tags** to **Selected branches and tags** with the branch `main`, so that a workflow changed on another branch cannot use it, and clear **Allow administrators to bypass configured protection rules**. In a private repository these rules [depend on your GitHub plan](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments) (retrieved 2026-12-18). Give it the variables `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID` (identifiers, not secrets) and `BREAKINGB_DEPLOY_ENV`: the lines of a `deploy.env` (copy `deploy.env.example`). The identity is not a person and is never made an Admin, so set `BREAKINGB_ADMINS` (a group is easiest to keep up to date) and the budget email there.
4. Run **Deploy** with the release tag. It shows the plan and, when the resource group exists, Azure's preview of each change (**what-if**), and changes nothing, unless you clear that box.

## Remove it

```bash
curl -fsSLO https://github.com/perspectivism/breaking-b/releases/download/v<version>/teardown.sh
bash teardown.sh --resource-group rg-breaking-b --deployment-id <deployment ID>
```

[Teardown](teardown.md) explains what it deletes and what it leaves. If the terminal closes while it runs, Azure carries on deleting; run the same command again to finish and check what is left.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| Preflight: a tool is missing or too old | Run the install or upgrade command it prints, such as `brew install jq` or `az upgrade`. |
| Git Bash on Windows is refused | Run `deploy.sh` from WSL or Azure Cloud Shell. |
| The terminal or Cloud Shell session ended during the deployment | [If the run stops partway](#if-the-run-stops-partway). |
| Preflight: vCPU quota, or a machine size that is not offered | Run the command it prints, which uses another generation of machines (`--node-generation`), or ask for the quota it names in **Azure portal > Quotas > Compute**. A smaller size or another region can also help. |
| Preflight: model quota | Request more for the region, or choose another region or a model from the list it prints. |
| Preflight: name taken | Choose another `--name`, or purge the soft-deleted resource that holds it (`teardown.sh --purge`). |
| Preflight: permission | Ask for the role it names on the subscription or resource group. |
| Preflight: "Could not check your quota for the … machines" | Azure's list of quotas has no entry under the name its machine sizes give. The deployment goes on; if Azure refuses for quota, raise it in **Azure portal > Quotas > Compute** and run `deploy.sh` again. |
| Preflight: any other "Could not check …" | You lack the role the message names: Reader on the subscription for the providers, node sizes and quota; Contributor there, or another role that allows it, for whether the names are free. The deployment goes on without the check. |
| Preflight: Azure does not let the subscription create PostgreSQL servers in the region | Some subscriptions, such as Visual Studio, student and sponsored ones, may use [only some regions](https://learn.microsoft.com/azure/postgresql/troubleshoot/how-to-resolve-capacity-errors). Choose another `--location`, or ask Azure support for access. A deployment cannot move: if an earlier run already created resources, [tear them down](teardown.md) first. |
| Azure did not take the certificate file | See [The certificate file](#the-certificate-file); the message shows Azure's reason. |
| The app or Grafana does not answer over Hypertext Transfer Protocol Secure (HTTPS) | Look at **Needs attention**: the certificate must be in the Key Vault as `breaking-b`, for both hostnames, and each hostname's address record must point to the gateway's address. If all are so, see [HTTPS and the address](troubleshooting.md#https-and-the-address). |
| Flux has not finished | `deploy.sh --show-endpoints` again later; the [troubleshooting guide](troubleshooting.md#flux) shows how to read Flux's status. |
| The deployment stops at the budget, or "Could not read the budgets" | On a new subscription, budgets can take [up to 48 hours](https://learn.microsoft.com/azure/cost-management-billing/costs/quick-create-budget-bicep#prerequisites) (retrieved 2027-01-01) to become available. Run `deploy.sh` again with the same `--name` after that. |
| The deployment failed | Run `deploy.sh` again with the same settings, or tear down what was created. |
| The cluster is stopped | Nothing answers, and Azure changes no stopped cluster. Start it with the command it prints, then run `deploy.sh` again. |
| "The app's nodes are …" or "The cluster runs on … machines" | The size or `--node-generation` asked for needs other machines. Run the command it prints, then `deploy.sh` again: [Changing the machines](upgrade.md#changing-the-machines). |

## Related

- [Azure Developer CLI](azd.md)
- [Costs](../specification/costs.md)
- [Database access](database-access.md)
- [Deploy flags](../reference/deploy-flags.md)
- [Deployment design](../specification/deployment.md)
- [Teardown](teardown.md)
