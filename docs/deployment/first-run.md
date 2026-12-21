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

Sign in to the web app as an Admin; setup opens by itself and shows which of its five steps you are on. Nothing is saved until **Finish setup**, and the server checks every choice again then. Until then the footer links only **About**, which opens over setup and keeps your choices.

1. **CPT codes.** Healthcare Common Procedure Coding System (HCPCS) Level II codes are always included. Choose one:
   - **No CPT codes**, the default: Level II only, such as drugs, supplies, equipment and ambulance services.
   - **CPT codes from CMS files**: the CPT codes and descriptions in CMS's own pricing files, such as the physician fee schedule.
   - **CPT codes from CMS files and your own AMA file**: the same, plus descriptions from a CPT data file you license from the American Medical Association (AMA), uploaded afterwards on the CPT content page.

   For either of the last two, read CMS's license text as Breaking B last read it, tick each statement, and accept. Then choose where CPT content is served, and whether artificial intelligence (AI) may use it: turn on **Use CPT content with AI** and confirm each destination that applies (Foundry when connected, MCP when that channel is on). Every channel and destination starts off. [Data licensing](../data-licensing.md#cpt-content) explains each.

   ![First-run setup at the CPT codes step, with CPT codes from CMS files chosen, a synthetic license text in a scrolling box, the statements to tick, an optional license end date, and Accept and continue still disabled.](../screenshots/setup-cpt.png)

2. **Data updates.** How often each dataset is checked, whether a release that passes every check publishes by itself, how many earlier years to load, and whether users may load data.
3. **Notifications.** Optionally, a public `https://` webhook address that receives each notice for Admins. Notices also appear on the Status page.
4. **AI features.** Optional. Without a Foundry resource, the step opens with a box that says AI stays off and how to connect one: `scripts/ai-setup.sh` on a local instance, `deploy.sh --ai on` on Azure ([AI features](../ai-features.md#local-setup)). Web lookup is a separate choice, needing AI on: the screen states the search backend's data-handling and cost terms, and turning it on confirms them. The same section sets the usage limits, which an Admin can change later in **Settings**, and, with Entra sign-in and Foundry connected, the programs that may run paid lookups, by the Object ID shown under **Enterprise applications** in the Microsoft Entra admin center, not the Application (client) ID.
5. **Finish.** Review and finish. The Licenses page opens, and everyone else can sign in.

## Licenses

**Finish setup** opens the Licenses page. It lists the CPT license, the American Dental Association (ADA) license for dental codes, each Medicare contractor's terms of use, which cover the CPT rows of its fee files, and the license CMS shows for its outpatient code editor files. Each shows its text with its statements unticked. Tick every statement of each license you hold, choose where CPT content is served, then **Accept selected and load data**: Breaking B accepts them together and loads the current year, with what the licenses add within about a minute ([data licensing](../data-licensing.md#licenses-page)).

## What you get

The Status page, under **Administration** in the footer, lists the instance's addresses, what needs attention, the dates of service each payment system can price, and when each dataset is checked next (ADM-06). Its AI section shows each model role's deployment, model, status and latest evaluation, and whether the instance signs in to Foundry as its runtime identity. It shows Grafana at `<publicUrl>/grafana/` on Azure and with Helm; it lists only `https://` addresses, so with Docker Compose Grafana is left out and stays at the `http://127.0.0.1` address in [Docker Compose](docker-compose.md).

![The Status page: what needs attention, including a release published with critical findings, the release findings list with that release waiting for a decision, the web app, API description, MCP and Grafana addresses, the available pricing dates for each payment system, the data in use with when each dataset was last checked and is checked next, and the AI section: AI features and web lookup off, a Foundry resource connected, and each model role with its deployment, model and status.](../screenshots/admin-status.png)

## Changing a choice later

Each choice has its own page under **Administration**: Licenses, CPT content, Settings, and Webhooks for notices. Setup cannot be run again. Every change is in the audit log.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| No setup page, only **Breaking B is being set up** | The account lacks the Admin role. Assign it in Entra, then sign in again |
| No license text to accept | Breaking B reads CMS's license text at its next data check. Choose None now and accept later on the CPT content page |
| **AI features** cannot be turned on | No Foundry resource is connected to this instance |
| **Setup is already finished** | Another Admin finished it. Change each choice on its own page |

## Related

- [Access control](../security/access-control.md)
- [ADR 0026: administration](../adr/0026-administration.md), an architecture decision record
- [Data licensing](../data-licensing.md)
- [Settings reference](../reference/settings.md)
