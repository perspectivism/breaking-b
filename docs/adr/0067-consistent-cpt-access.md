# 0067: Consistent access to CPT content following license acceptance

- **Status:** Accepted
- **Date:** 2026-12-24
- **Affected scope:** ADM-10, CPT-05, CPT-10

## Context and problem statement

Under [ADR 0063](0063-simple-first-use.md), accepting the Current Procedural Terminology (CPT) content license enabled access through the web application only. Access through the Representational State Transfer (REST) application programming interface (API), bulk results and exports, archived file downloads, and Model Context Protocol (MCP) server required separate configuration.

Because CPT codes are integral to Medicare Part B reimbursement estimation, these restrictions created inconsistent functionality across supported interfaces, even after an administrator accepted the license.

A consistent first-use experience is desirable, provided that administrators explicitly authorize the intended uses of CPT content and that acceptance and attestation requirements remain enforced.

Artificial intelligence (AI) integrations, including MCP and Foundry, require additional administrator attestations confirming that the intended use of CPT content is permitted under the applicable license (CPT-05).

## Considered options

1. **Enable only the web application by default.** Retains the most restrictive initial configuration but requires administrators to enable other interfaces individually.
2. **Preselect all channels while requiring separate AI authorization.** Improves consistency across conventional interfaces but leaves MCP unavailable until its additional authorization is completed.
3. **Preselect supported channels and AI uses, with explicit attestations presented at the point of confirmation.** Provides a unified authorization workflow while preserving administrator control over each permitted use.

## Decision outcome

Option 3.

- **Unified license acceptance.** First-run setup and the Licenses page preselect all supported CPT content channels when the license is newly accepted. AI use through MCP, Foundry and web search, connected or not, is also preselected, subject to the corresponding administrator attestations.
- **Explicit administrator authorization.** Attestations can be read in full on the page where they are confirmed, and are recorded with the administrator's identity and timestamp. Administrators may deselect any channel or AI use that is not permitted under their license. Attestations associated with deselected uses are not submitted.
- **Transparent scope of acceptance.** First-run setup identifies the interfaces through which CPT content will be available and the AI integrations authorized to receive it.
- **Atomic configuration changes.** In first-run setup and on the Licenses page, acceptance of the CPT license, channel permissions, and attestations are persisted together. Concurrent license changes are processed one at a time, and accepting a license that another administrator has just accepted there is rejected.
- **Administrative control.** The CPT content page preselects supported channels following license acceptance when none are configured, subject to administrator review and confirmation.
- **Fail-closed enforcement.** CPT content remains unavailable until an administrator accepts the license. The server enables only explicitly submitted permissions. Withdrawing license acceptance disables access across all channels.
- **Separate web search authorization.** Web search requires its own attestation, preselected with the others and also offered in Settings when web lookup is turned on. Web lookup stays off until an administrator turns AI on, and each lookup needs its own approval.
- **Backward compatibility.** Existing installations retain their configured permissions.

### Consequences

- Licensed CPT content is consistently available across authorized interfaces from initial setup.
- Administrators retain granular control over the distribution and use of CPT content.
- License acceptance presents a broader default scope of intended use. Administrators remain responsible for ensuring that each authorized use is permitted under their applicable CPT license terms.
- Acceptance and attestation requirements remain enforced independently of interface defaults.

## Related

- [ADR 0063: Simple first use](0063-simple-first-use.md)
- [Data licensing](../data-licensing.md#cpt-content)
- [First-run setup](../deployment/first-run.md)
