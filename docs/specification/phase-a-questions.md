# Phase A questions

Answers to [Spec 2, section 30](../../specs/02-application/spec.md#30-open-questions-to-resolve-in-phase-a), by its numbering. **Status: draft (Spec 2 A1),** researched 2026-12-08. _Open_ items name what is missing; a proposal becomes a decision only in an architecture decision record (ADR).

Abbreviations: application programming interface (API), Azure Kubernetes Service (AKS), Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT), Domain Name System (DNS), Healthcare Common Procedure Coding System (HCPCS), Kubernetes Event-driven Autoscaling (KEDA).

## Contents

- [Data and payment rules](#data-and-payment-rules)
- [Platform](#platform)
- [Artificial intelligence](#artificial-intelligence)
- [Related](#related)

## Data and payment rules

| Question | Status | Answer |
| --- | --- | --- |
| 1. Dataset locations | Partly | [Dataset inventory](dataset-inventory.md); some routes and all terms are open |
| 2. Adjustments and cost sharing | Partly | Per system in the payment documents. Parameters for 2027 are in the [inventory](dataset-inventory.md#parameters). Open: the complete order of adjustments |
| 6. Memory footprint | Answered (C3) | Every dataset stays in memory. The largest, the practitioner procedure-to-procedure edits in effect, holds 21.1 mebibytes (MiB) a quarter, and the outpatient hospital ones 16.7 ([ADR 0036](../adr/0036-coding-edits.md)) |
| 9. ZIP centroids and counties | Proposed | Census Bureau [gazetteer](https://www.census.gov/geographies/reference-files/time-series/geo/gazetteer-files.html) points and the [ZIP area to county file](https://www2.census.gov/geo/pdfs/maps-data/data/rel2020/zcta520/explanation_tab20_zcta520_county20_natl.pdf). Census says its materials [are free to reproduce](https://www2.census.gov/geo/pdfs/maps-data/data/tiger/tgrshp2026/TGRSHP2026_TechDoc_Ch1.pdf) and asks for a citation. Its ZIP areas approximate postal ZIP codes, so some ZIPs will have no match, and an area can span counties |
| 10. License terms per file | Partly | CPT presence and routes are in the inventory. CMS's [license page](https://www.cms.gov/license/ama?file=/files/zip/medicare-ncci-q1-2027-hospital-ptp-edits-ccioph-v330r0-f1.zip) limits CPT to internal use within an organization in the United States, for programs CMS administers, and bars commercial use, derivative works and copies to anyone not bound by it. It states no end date; its copyright line reads 1995 to 2025. CMS shows the same agreement for the directly linked unit limit and add-on tables' paths, so they are retrieved only under an accepted license (C3). Open: the terms of files without CPT |
| 11. Landing pages and file names | Partly | Landing pages done. Open: history, revision naming and layout changes for most datasets |
| 12. Level I codes in public files | Partly | Drug pricing files: yes, 32 rows in October 2026. HCPCS, ambulance and equipment files: none seen |
| 15. Lesser-of rules and charges | Partly | [Physician](../payment-systems/physician-fee-schedule.md), [laboratory](../payment-systems/clinical-lab.md) and [surgical center](../payment-systems/asc.md) rules found. Open: the rest, and charges of zero |
| 18. Contractor fee schedules | Decided 2026-12-08 | The maintainer chose to start R2 with [First Coast](https://medicare.fcso.com/fees) (Florida): its page lists contractor-priced fees, last updated April 7, 2026, and its HTML shows no agreement. [CGS](https://www.cgsmedicare.com/partb/fees/index.html) and [Noridian](https://med.noridianmedicare.com/en/web/jeb/fees-news/fee-schedules/contractor-status-codes-c-status) present one. [Novitas](https://www.novitas-solutions.com/webcenter/portal/MedicareJH/pagebyid?contentId=00027372) publishes fees but no list of codes. Its 2026 contractor-priced Florida files were downloaded unopened once its terms were accepted. Open: their format and CPT content; Palmetto, NGS and WPS; equipment contractors |
| 19. Remittance sources | Partly | Settled in G1 from public CMS documents: the amount fields, the patient control number that matches a payment to its claim, and reason 253 for sequestration ([835 field rules](../bulk-and-edi.md#835-field-rules)). Open: remark code descriptions and claim status code meanings ([open items](../open-items.md#decisions)) |
| 20. National payment file | Partly | Located; terms open |
| 21. Publication dates | Partly | Some links state an update date, on the HCPCS, ZIP, drug, ambulance, equipment and laboratory pages. None was found for relative values. A page's own modified date covers the whole page, so it is not used. Files without a stated date use "First observed by Breaking B". Open: dates inside files, and the other pages |
| 23. Qualifying participant status | Partly | Physician files: separate in 2026, combined from January 2027. Anesthesia files: two locality columns in both years. Open: the values by locality in the physician files |

**Other Part B payment systems (PS-01).** Decided in [ADR 0016](../adr/0016-payment-scope.md): add none of these now, and say they are unsupported. Each has its own CMS payment page: [dialysis](https://www.cms.gov/medicare/payment/prospective-payment-systems/end-stage-renal-disease-esrd), [federally qualified health centers](https://www.cms.gov/medicare/payment/prospective-payment-systems/fqhc_pps), [home infusion therapy](https://www.cms.gov/medicare/payment/fee-for-service-providers/home-infusion-therapy), [opioid treatment programs](https://www.cms.gov/medicare/payment/opioid-treatment-program) and [vaccines](https://www.cms.gov/medicare/payment/part-b-drugs/vaccine-pricing). Their rules were not researched.

## Platform

| Question | Status | Answer |
| --- | --- | --- |
| 3. Deploy to Azure button | Open | Microsoft's [limitations page](https://learn.microsoft.com/graph/templates/bicep/limitations) does not mention portal deployment. It does say `what-if` and deployment stacks do not support Microsoft Graph resources, so previews omit them |
| 4. Ingress | Partly | The [application routing Gateway API](https://learn.microsoft.com/azure/aks/app-routing-gateway-api). Managed NGINX support ends in November 2026. It has no rate limiting or request size limits, so the application enforces both. Microsoft documents Azure DNS and Key Vault certificates. Chosen in [ADR 0014](../adr/0014-aks-hosting.md). Open: the domain and certificate (before B12) |
| 5. Autoscaling from PostgreSQL | Partly | The [KEDA scaler](https://keda.sh/docs/2.21/scalers/postgresql/) signs in to a flexible server through a managed identity and scales on a query. Open: which version AKS installs, and a test from zero |
| 8. Migration and test libraries | Answered | DbUp, tested on .NET 10 with two runners at once ([ADR 0007](../adr/0007-migrations.md)); ArchUnitNET, whose first .NET 10 run is in B1 ([ADR 0005](../adr/0005-modular-monolith.md)) |
| 13. Notifications | Decided 2026-12-08 | In-app notices, and webhooks carrying no sensitive data; email deferred past R1 (maintainer). Azure Communication Services email [retires on September 30, 2028](https://learn.microsoft.com/azure/communication-services/acs-retirement-and-breaking-changes-guide) |
| 14. Listing role assignments | Answered | [`Application.Read.All`](https://learn.microsoft.com/graph/api/serviceprincipal-list-approleassignedto), the least privileged application permission, granted by a tenant administrator and optional ([ADR 0011](../adr/0011-sign-in.md)) |

## Artificial intelligence

| Question | Status | Answer |
| --- | --- | --- |
| 7. Model shortlist | Proposed | Provisional defaults: `gpt-6-luna` for explanations (alternative `gpt-5.6-luna`), `gpt-6-sol` for proposals (alternative `gpt-5.6-terra`) and `text-embedding-3-small` for embeddings (alternative `text-embedding-3-large`). All are sold by Azure and [available in every listed United States data zone region](https://learn.microsoft.com/azure/foundry/foundry-models/concepts/models-sold-directly-by-azure-region-availability). Tier 1 [quota](https://learn.microsoft.com/azure/foundry/openai/quotas-limits) is 100,000 tokens per minute for each text model and 1,000,000 for each embedding model in that data zone. Some tiers must request quota for GPT-5.6 and GPT-6. The embedding models [retire on February 9, 2028](https://learn.microsoft.com/azure/foundry/openai/concepts/model-retirement-schedule). Open: upgrade policy, data-handling terms, prices, and evaluation criteria |
| 16. Web search tool | Partly | The [web search tool](https://learn.microsoft.com/azure/foundry/agents/how-to/tools/web-search) uses Web IQ when added directly, Grounding with Bing Search through a toolbox, and Bing Custom Search when restricted to domains. Microsoft's Data Protection Addendum does not cover data sent to either Bing service, and Web IQ data may leave the Azure compliance boundary. Documented output includes queries and cited URLs. The [Web IQ Terms of Use](https://www.microsoft.com/en-us/webiq/webiq-legal), read 2026-12-10, limit storing, caching and indexing results and links, and using them to evaluate models. Breaking B keeps only its own findings and fetch records ([open item 36](../open-items.md)) |
| 17. Local sign-in | Decided 2026-12-10 | Device-code sign-in inside the API container, since 2026-12-29 also in a browser, token cache in a named volume, Foundry User role ([ADR 0029](../adr/0029-local-foundry-sign-in.md)). Open: a real sign-in, renewal and sign-out at the host test, which also settles the role Microsoft's pages name differently |
| 22. Usage and cost | Partly | Web IQ [charges $7 per 1,000 web calls](https://learn.microsoft.com/en-us/web-iq/resources/pricing) (retrieved 2026-12-08); Bing grounding is [priced separately](https://www.microsoft.com/bing/apis). [`max_tool_calls`](https://learn.microsoft.com/dotnet/api/azure.ai.agentserver.contracts.generated.responses.createresponserequest.maxtoolcalls?view=azure-dotnet-preview), documented in a preview library, caps built-in tool calls per response. Foundry [cost controls](https://learn.microsoft.com/azure/foundry/agents/how-to/manage-hosted-agent-costs), in preview, exclude web search and can overshoot, so Breaking B enforces its own limits. [Usage appears within minutes and cost in 8 to 24 hours](https://learn.microsoft.com/azure/foundry/concepts/optimize-costs). Project cost needs [Cost Management Reader](https://learn.microsoft.com/azure/foundry/concepts/cost-management-permissions) on the resource group, which exposes all spending there. Open: searches per run, whether one tool call is one billed search, default limits and timeouts, and CMS reference amounts |

## Related

- [Dataset inventory](dataset-inventory.md)
- [Open items](../open-items.md)
