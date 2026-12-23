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

- A running instance, and an account that holds the Admin role, assigned in the Microsoft Entra admin center ([Access control](../security/access-control.md#roles)).
- To use Current Procedural Terminology (CPT) content: the authority to accept the license that the Centers for Medicare & Medicaid Services (CMS) shows for its files. Breaking B never accepts a license for you.

Until setup is finished, the application programming interface (API) and Model Context Protocol (MCP) server answer `503`, and people who are not Admins see **Breaking B is being set up**.

## Steps

Sign in to the web app as an Admin; setup opens by itself on one page. **Accept all and start pricing** accepts the licenses listed there, keeps the defaults, uses the lists of payment modifiers and codes Medicare's manuals publish as soon as Breaking B has read them ([decision 0021](../adr/0021-payment-modifiers.md)), loads the current year and opens the worksheet. Nothing else is needed.

To decide each yourself, choose **Choose licenses and settings**, which shows which of its two steps you are on. Nothing is saved until **Finish setup**, and the server checks every choice again then. Until then the footer links only **About**, which opens over setup and keeps your choices.

1. **Licenses.** Healthcare Common Procedure Coding System (HCPCS) Level II codes, such as drugs, supplies, equipment and ambulance services, need no license. The step lists every license that lets in more ([Licenses](#licenses)), each with what it covers, its text folded under **Read the license**, and one **I accept** box, with the statements that box confirms listed beside it. **Accept all** ticks every box. None is ticked to begin with.

   ![First-run setup's first page: each license with what it covers, the CPT license's statements and synthetic text open under Read the license and what you confirm, and the Accept all and start pricing button.](../screenshots/setup-licenses.png)

2. **Options.** The defaults, in a short list, with **Change defaults** folded below them:
   - **CPT codes**, once the CPT license is ticked: where CPT content is shown, the web app only by default, and whether artificial intelligence (AI) may use it: turn on **Use CPT content with AI** and confirm each destination that applies (Foundry when connected, MCP when that channel is on). [Data licensing](../data-licensing.md#cpt-content) explains each.
   - **Medicare's payment lists**, once the CPT license is ticked: whether to use the modifiers and codes Medicare's manuals name as soon as each is read, on by default. Without it, claims that need them are not priced until an Admin saves the lists on the CPT content page. A list Medicare changes later always waits for an Admin.
   - **Medicare data**: how often each dataset is checked, whether a release that passes every check publishes by itself, how many earlier years to load, and whether users may load data.
   - **Notifications**: optionally, a public `https://` webhook address that receives each notice for Admins. Notices also appear on the Status page.
   - **AI features**: optional. Without a Foundry resource, the section opens with a box that says AI stays off and how to connect one: `scripts/ai-setup.sh` on a local instance, `deploy.sh --ai on` on Azure ([AI features](../ai-features.md#local-setup)). Web lookup is a separate choice, needing AI on: the screen states the search backend's data-handling and cost terms, and turning it on confirms them. The same section sets the usage limits, which an Admin can change later in **Settings**, and, with Entra sign-in and Foundry connected, the programs that may run paid lookups, by the Object ID shown under **Enterprise applications** in the Microsoft Entra admin center, not the Application (client) ID.

   **Finish setup** checks the folded fields too, opening them at the first error. It saves the CPT license with the options, or nothing; then accepts the other licenses ticked, opens the worksheet and loads the current year. A bar above every screen shows how many releases have loaded until the load ends. Everyone else can then sign in.

To use your own AMA data file for CPT descriptions, choose it afterwards on the CPT content page.

## Licenses

The list holds the CPT license that CMS shows for its files, the American Dental Association (ADA) license for dental codes, the National Uniform Claim Committee (NUCC) notice for provider taxonomy codes, each Medicare contractor's terms of use, which cover the CPT rows of its fee files, and the license CMS shows for its outpatient code editor files. A license whose text Breaking B has not read yet says so and is accepted later. The **Licenses** page under **Administration** shows the same list, to accept more or withdraw one ([data licensing](../data-licensing.md#licenses-page)).

## What you get

The Status page, under **Administration** in the header, lists the instance's addresses, what needs attention, the dates of service each payment system can price, and when each dataset is checked next (ADM-06). Its AI section shows each model role's deployment, model, status and latest evaluation, and whether the instance signs in to Foundry as its runtime identity. It shows Grafana at `<publicUrl>/grafana/` on Azure and with Helm; it lists only `https://` addresses, so with Docker Compose Grafana is left out and stays at the `http://127.0.0.1` address in [Docker Compose](docker-compose.md).

![The Status page: what needs attention, including a release published with critical findings, the release findings list with that release waiting for a decision, the web app, API description, MCP and Grafana addresses, the available pricing dates for each payment system, the data in use with when each dataset was last checked and is checked next, and the AI section: AI features and web lookup off, a Foundry resource connected, and each model role with its deployment, model and status.](../screenshots/admin-status.png)

## Changing a choice later

Each choice has its own page under **Administration**: Licenses, CPT content, Settings, and Webhooks for notices. Setup cannot be run again. Every change is in the audit log.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| No setup page, only **Breaking B is being set up** | The account lacks the Admin role. Assign it in Entra, then sign in again |
| A license says its text is not read yet | Breaking B reads CMS's license text at its next data check. Finish without it, and accept it later on the Licenses page |
| **AI features** cannot be turned on | No Foundry resource is connected to this instance |
| **Setup is already finished** | Another Admin finished it. Change each choice on its own page |
| Setup finished, but a license was not accepted | The bar above the worksheet says why. Accept it on the Licenses page |

## Related

- [Access control](../security/access-control.md)
- [ADR 0026: administration](../adr/0026-administration.md), an architecture decision record
- [Data licensing](../data-licensing.md)
- [Settings reference](../reference/settings.md)
