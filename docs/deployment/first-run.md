# First-run setup

What an Admin chooses before anyone can use a new Breaking B instance (ADM-10), and what the instance shows until then.

Abbreviations: architecture decision record (ADR).

## Contents

- [Prerequisites](#prerequisites)
- [Steps](#steps)
- [Licenses](#licenses)
- [What you get](#what-you-get)
- [Changing a choice later](#changing-a-choice-later)
- [Troubleshooting](#troubleshooting)
- [Related](#related)

## Prerequisites

- A running instance, and an account that holds the Admin role, assigned in the Microsoft Entra admin center ([Access control](../security/access-control.md#roles)). A local instance signs you in as an Admin by itself.
- To use Current Procedural Terminology (CPT) content: the authority to accept the license that the Centers for Medicare & Medicaid Services (CMS) shows for its files. Breaking B never accepts a license for you.

Until setup is finished, the application programming interface (API) and Model Context Protocol (MCP) server answer `503`, and people who are not Admins see **Breaking B is being set up**.

## Steps

Sign in to the web app as an Admin; setup opens by itself on one page. **Accept all and start pricing** accepts the licenses listed there, keeps the defaults, confirms the statements listed with each license, for CPT content sent to MCP clients too, uses the lists of payment modifiers and codes Medicare's manuals publish as soon as Breaking B has read them ([decision 0021](../adr/0021-payment-modifiers.md)), and opens the worksheet. Nothing else is needed.

Breaking B starts downloading Medicare's files when it first starts, the license texts before anything else, so the button waits only until those are read. What loads before you accept needs no license. A progress bar on the page shows the part done and about how many minutes are left. In the browser that finished setup it then stands above every screen until the load ends, and opens to which services can be priced already. You can enter a claim meanwhile: each line's rate appears as soon as its files are in, and **Price claim** opens once nothing the claim needs is missing ([decision 0065](../adr/0065-first-load.md)). Nothing needs a reload, then or later: a page left open notices newer data within about a minute.

To decide each yourself, choose **Choose licenses and settings**, which shows which of its two steps you are on. Nothing is saved until **Finish setup**, and the server checks every choice again then. Until then the footer links only **About**, which opens over setup and keeps your choices.

1. **Licenses.** Healthcare Common Procedure Coding System (HCPCS) Level II codes, such as drugs, supplies, equipment and ambulance services, need no license. The step lists every license that lets in more ([Licenses](#licenses)), each with what it covers, its text folded under **Read the license**, and one **I accept** box, with the statements that box confirms listed beside it. **Accept all** ticks every box. None is ticked to begin with.

   ![First-run setup's first page: each of the five licenses by name, the CPT license's coverage, statements and synthetic text open under Read the license and what you confirm, then the Accept all and start pricing button, a short list of what it turns on, and how many of Medicare's price lists are ready, with what happens to the others.](../screenshots/setup-licenses.png)

2. **Options.** The defaults, in a short list, with **Change defaults** folded below them:
   - **CPT codes**, once the CPT license is ticked: where CPT content can be used, and whether artificial intelligence (AI) may use it. Both start selected, the second for each destination that applies (Foundry and web lookup, also if you turn them on only later, and MCP when that channel is on). The list shows the statement **Finish setup** confirms for each. Untick what your license does not allow. [Data licensing](../data-licensing.md#cpt-content) explains each.
   - **Medicare's payment lists**, once the CPT license is ticked: whether to use the modifiers and codes Medicare's manuals name as soon as each is read, on by default. Without it, claims that need them are not priced until an Admin saves the lists on the CPT content page. A list Medicare changes later always waits for an Admin.
   - **Medicare data**: how often each dataset is checked, whether a release that passes every check publishes by itself, how many earlier years to load (last year by default, after this year's, and none before 2025; next year's files always load once CMS publishes them), and whether users may load data.
   - **Notifications**: optionally, a public `https://` webhook address that receives each notice for Admins. Notices also appear on the Status page.
   - **AI features**: optional. Without a Foundry resource, the section opens with a box that says AI stays off and how to connect one: `scripts/ai-setup.sh` on a local instance, `deploy.sh --ai on` on Azure ([AI features](../ai-features.md#local-setup)). Turning AI on ticks web lookup too, which you can untick: the screen states the search backend's data-handling and cost terms, and saving with it ticked confirms them. The same section sets the usage limits, which an Admin can change later in **Settings**, and, with Entra sign-in and Foundry connected, the programs that may run paid lookups, by the Object ID shown under **Enterprise applications** in the Microsoft Entra admin center, not the Application (client) ID.

   **Finish setup** checks the folded fields too, opening them at the first error. It saves the CPT license with the options, or nothing; then accepts the other licenses ticked and opens the worksheet. Everyone else can then sign in.

To use your own AMA data file for CPT descriptions, choose it afterwards on the CPT content page.

## Licenses

The list holds the CPT license that CMS shows for its files, the American Dental Association (ADA) license for dental codes, the National Uniform Claim Committee (NUCC) notice for provider taxonomy codes, each Medicare contractor's terms of use, which cover the CPT rows of its fee files, and the license CMS shows for its outpatient code editor files. A license whose page did not answer says so: finish without it, and Breaking B tries again every hour and tells Admins when it is ready to accept. The **Licenses** page under **Administration** shows the same list, to accept more or withdraw one ([data licensing](../data-licensing.md#licenses-page)).

## What you get

The Status page, under **Administration** in the header, starts with what needs attention. Below it is a row for each other question, with its answer; open one for the details (ADM-06): **What you can price** lists the dates of service each payment system can price, **Medicare files** each dataset's releases and next check, **Tools and addresses** how to connect your own program or an AI assistant and open Grafana, and **Bulk jobs and Admin role** the job queue and who holds the role. **AI features** shows each model role's deployment, model, status and latest evaluation, and whether the instance signs in to Foundry as its runtime identity. Grafana is at its own host name on Azure and with Helm ([who can open it](azure.md#who-can-open-grafana)), and at `http://127.0.0.1:3000/grafana/` with [Docker Compose](docker-compose.md).

![The Status page: what needs attention, including a release in use that changed far more than usual, when Medicare was last checked for new files with the Check for new files now button, then a row each for what you can price, open with the dates of service each payment system can price, Medicare files, AI, tools and addresses, and bulk jobs and the Admin role, closed with their answers.](../screenshots/admin-status.png)

## Changing a choice later

Each choice has its own page under **Administration**: Licenses, CPT content, Settings, and Webhooks for notices. Setup cannot be run again. Every change is in the audit log.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| No setup page, only **Breaking B is being set up** | The account lacks the Admin role. Assign it in Entra, then sign in again |
| A license could not be read | The website that has it did not answer. Finish without it: everything it does not cover can be priced. Breaking B tries again every hour, and a banner says when it is ready to accept. To try at once, choose **Check for new files now** on the Status page |
| A code or a line says **still loading** | Its files have not arrived yet. The rate appears when they are ready; the bar above every screen, in the browser that finished setup, shows how far the load is |
| A bulk file is refused because files are still loading | Upload it once the load has ended; the job page takes it then |
| **AI features** cannot be turned on | No Foundry resource is connected to this instance |
| **Setup is already finished** | Another Admin finished it. Change each choice on its own page |
| Setup finished, but a license was not accepted | The bar above the worksheet says why. Accept it on the Licenses page |

## Related

- [Access control](../security/access-control.md)
- [ADR 0026: administration](../adr/0026-administration.md), an architecture decision record
- [Data licensing](../data-licensing.md)
- [Settings reference](../reference/settings.md)
