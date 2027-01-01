# Settings

<!-- Generated from the settings records in src/BreakingB.Admin by make docs. Do not edit. -->

The settings an Admin changes in administration, each section saved whole with `PUT /api/v1/admin/settings/{section}` and checked against the fields below: an unknown field or a value out of range is refused, and nothing changes. Every change is audited with the old and new values. Export and import carry every section; an import never changes `cpt` ([REST API](../api.md#administration)).

Abbreviations: Centers for Medicare & Medicaid Services (CMS), Model Context Protocol (MCP), Representational State Transfer (REST).

## Contents

- [ingestion](#ingestion)
- [retention](#retention)
- [ai](#ai)
- [cpt](#cpt)
- [Related](#related)

## ingestion

When CMS data is checked, downloaded and published, and who may load it (ING-07, ING-13, ING-15, ING-22, ING-23).

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `checkEvery` | duration | `"1.00:00:00"` | How often each dataset is checked, as days.hours:minutes:seconds, from 1 to 744 hours (31 days). |
| `autoDownload` | true or false | `true` | Whether a new release is downloaded when it is found. |
| `autoPublish` | true or false | `true` | Whether a release that passes every check is published without asking. |
| `yearsBack` | whole number | `1` | Calendar years loaded before the current one, from 0 to 3, after the current one's files. Claims are filed within a year of the date of service (42 CFR 424.44(a)(1)); older years load on demand. |
| `applyMappingPacks` | true or false | `false` | Whether a mapping pack's definitions are used without an Admin's approval. |
| `userLoads` | true or false | `true` | Whether signed-in users may load releases from the catalog. |
| `userLoadYearsBack` | whole number, optional | empty | How many calendar years back users may load, from 0; empty is no limit. |
| `loadingApplications` | list of text | `[]` | Object IDs of application identities that may load releases. Kept trimmed and in lower case. |
| `bounds` | fields | see below | How far a release may differ from the one before it before the difference is a warning or critical. A release is published either way. |
| `bounds.rowChangePercent` | number | `10` | The percentage of rows that may be removed before it is a warning. Added rows are only reported. |
| `bounds.extremeRatio` | number | `2` | How many times larger or smaller an amount must become to count as extreme; above 1. |
| `bounds.extremeShare` | number | `0` | The percentage of amounts that may change by more than the extreme ratio before it is critical. |
| `bounds.largeChangePercent` | number | `25` | The percentage by which an amount must move to count as a large change. |
| `bounds.largeChangeShare` | number | `5` | The percentage of amounts that may make a large change before it is a warning. |
| `datasets` | dataset ID to fields | `{}` | Settings of one dataset, by its ID, that replace the ones above. |
| `datasets.<id>.paused` | true or false | `false` | Whether scheduled checks skip the dataset. |
| `datasets.<id>.autoPublish` | true or false, optional | empty | As above, for this dataset. |
| `datasets.<id>.yearsBack` | whole number, optional | empty | As above, for this dataset. |
| `datasets.<id>.bounds` | fields, optional | see below | As above, for this dataset. Some have limits of their own, measured on past releases: an extreme share of 2 for hospital outpatient and surgical center rates, 5 for the hospital outpatient rule, and 4 for Part B drugs, whose large-change share is 15. |
| `datasets.<id>.bounds.rowChangePercent` | number | `10` | The percentage of rows that may be removed before it is a warning. Added rows are only reported. |
| `datasets.<id>.bounds.extremeRatio` | number | `2` | How many times larger or smaller an amount must become to count as extreme; above 1. |
| `datasets.<id>.bounds.extremeShare` | number | `0` | The percentage of amounts that may change by more than the extreme ratio before it is critical. |
| `datasets.<id>.bounds.largeChangePercent` | number | `25` | The percentage by which an amount must move to count as a large change. |
| `datasets.<id>.bounds.largeChangeShare` | number | `5` | The percentage of amounts that may make a large change before it is a warning. |

## retention

How long bulk jobs and their results are kept (ADM-09).

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `bulkJobHours` | whole number | `24` | Hours a bulk job and its results are kept, from 1 to 720. |

## ai

Whether artificial intelligence (AI) features and web lookup are on (ADM-10).

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `enabled` | true or false | `false` | Whether AI features are on. Needs a Foundry endpoint. |
| `webLookup` | true or false | `false` | Whether AI may look up missing codes, descriptions and published rates on the web (AI-04). Needs webLookupTerms. |
| `webLookupTerms` | text, optional | empty | The web lookup terms the Admin was shown when turning web lookup on: send the id from webLookupTerms in the settings. Web lookup stays off when the search backend's terms change until an Admin confirms the new ones. |
| `maxOutputTokens` | whole number | `16000` | The most output tokens one AI request may use, a model's reasoning included, from 100 to 100,000 (ADM-11). |
| `dailyAnswers` | whole number | `1000` | AI requests a day for everything except web searches and search by meaning, across every user and client, from 1 to 100,000. Reading the pages a search found counts. An explanation takes one or two, a question up to six. The day starts at 00:00 Coordinated Universal Time (UTC). Soft: requests in flight can pass it. |
| `batchRequests` | whole number | `20` | Web lookup requests one batch may send, from 1 to 500. |
| `dailyRequests` | whole number | `300` | Web lookup requests a day, across every user and client, from 1 to 100,000. The day starts at 00:00 Coordinated Universal Time (UTC). |
| `batchSearches` | whole number | `60` | Billable searches after which a batch starts no more requests, when the search backend reports them, from 1 to 1,500. Soft: requests already sent can pass it. |
| `dailySearches` | whole number | `900` | Billable searches after which no more web lookups start that day, when the search backend reports them, from 1 to 300,000. Soft, like the batch threshold. |
| `codeFindingDays` | whole number | `90` | Days a code found by web lookup is kept, from 1 to 365 (AI-16). Like the other three, for findings saved from then on, from sources whose terms permit storing them. |
| `descriptionFindingDays` | whole number | `90` | Days a description found by web lookup is kept, from 1 to 365 (AI-16). |
| `priceFindingDays` | whole number | `30` | Days a provider's price found by web lookup is kept, from 1 to 365 (AI-16). |
| `rateFindingDays` | whole number | `30` | Days a Medicare rate found by web lookup is kept, from 1 to 365 (AI-16). |
| `lookupApplications` | list of text | `[]` | Object IDs of application identities that may run paid web lookups (IAM-02). Kept trimmed and in lower case. |

## cpt

What Current Procedural Terminology (CPT) content this instance uses, and where it is served (CPT-01 to CPT-03, CPT-10). Setup, the Licenses page and the CPT content page change it, and an import never does.

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `mode` | text | `"none"` | none, download (codes from CMS files) or upload (also an Admin's own descriptions). Set by accepting the CPT license, in setup or on the Licenses or CPT content page. |
| `channels` | fields | see below | Where Level I content is served. |
| `channels.web` | true or false | `false` | In the web app. |
| `channels.rest` | true or false | `false` | To other REST clients. |
| `channels.exports` | true or false | `false` | In bulk results and exports. |
| `channels.archivedFiles` | true or false | `false` | As downloads of original licensed files. |
| `channels.mcp` | true or false | `false` | To MCP clients; also needs the attestation for AI use on MCP. |

## Related

- [REST API: administration](../api.md#administration)
- [Data pipeline: settings](../data-pipeline.md#settings)
- [Data licensing: CPT content](../data-licensing.md#cpt-content)
