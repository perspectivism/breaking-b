# AGENTS.md

Guidance for artificial intelligence (AI) coding agents working in this repository (Claude Code, Codex or any other tool). These rules apply to every task. Tool-specific settings such as `.claude/settings.json` bind only that tool; the git hooks and continuous integration (CI) checks apply to every tool and every contributor. Task-specific instructions live in [`specs/`](specs/README.md).

## Contents

- [Project](#project)
- [Hard rules](#hard-rules)
- [How to work](#how-to-work)
- [Engineering conventions](#engineering-conventions)
- [Writing conventions](#writing-conventions)
- [Definition of done](#definition-of-done)
- [Related](#related)

## Project

Breaking B calculates Medicare Part B reimbursement estimates from Centers for Medicare & Medicaid Services (CMS) data, explains every calculation step, and exposes the same deterministic engine through a web app, a Representational State Transfer (REST) application programming interface (API), bulk comma-separated values (CSV) and electronic data interchange (EDI) pricing, and a Model Context Protocol (MCP) server. AI (Microsoft Foundry) explains results, assists with data adaptation and, when enabled, looks up missing codes and published rates as labeled references; it never calculates prices.

Stack: C# / .NET 10, ASP.NET Core, Angular + TypeScript, PostgreSQL (+ pgvector), Azure Blob Storage, Microsoft Foundry, Azure Kubernetes Service (AKS), Helm, Bicep, GitHub Actions, OpenTelemetry, Prometheus, Grafana.

## Hard rules

These are never broken. If a rule blocks legitimate work, record the blocker in the current `progress.md` and do something else.

### Secrets

- Never commit, print, log or read secrets, keys, tokens, connection strings with credentials, or kubeconfigs.
- The design needs no secrets: use managed identities, workload identity, Entra authentication and GitHub OpenID Connect (OIDC).
- Never bypass or disable git hooks: no `--no-verify`, no changing `core.hooksPath` (the maintainer and the dev container setup set it to `.githooks`), no removing hooks or making them non-executable. Never weaken `.claude/settings.json`.

### Git and GitHub

- Commit locally at checkpoints. **Never push**, add remotes, create repositories, pull requests or releases. The maintainer does that manually.
- Commit messages use Conventional Commits (`feat:`, `fix:`, `docs:`, `checkpoint:` ...).
- **AI attribution** (`Co-Authored-By` AI trailers, "Generated with" lines, session links) in commits and pull requests is the committer's choice. In clones where the maintainer enabled `breakingb.rejectAiAttribution` (see [specs/README.md](specs/README.md#step-by-step) step 1), never add it; the `commit-msg` hook rejects it there.

### Azure

- Never deploy, change or delete Azure resources unless the maintainer explicitly asks in the current session. Building, linting and `what-if` previews are fine when signed in.
- During autonomous build runs there is no Azure sign-in; build against fakes and recorded responses. Agents never run `az login`; the maintainer signs in.

### Current Procedural Terminology (CPT) content

- Never commit CPT codes, CPT descriptions or CPT modifiers (numeric and Category II modifiers included) anywhere: code, tests, fixtures, samples, docs, screenshots, logs, seed data or container images. CPT is licensed by the American Medical Association (AMA).
- Public examples, tests, fixtures, screenshots and docs use **Healthcare Common Procedure Coding System (HCPCS) Level II codes and applicable Level II modifiers only** (for example TC, RT, LT, KX, NU, RR).
- Describe CPT-shaped strings by shape, never by example. The shapes the guard checks, and where it checks them, are listed once, in the header of `scripts/guards/check-cpt.sh`, the check the pre-commit hook and CI run; other files point there instead of restating them. Guard tests build such strings at runtime from fragments, so no file contains a literal match.
- Rules that only occur with CPT are tested with synthetic codes in a format no real code can have, such as `TEST-0001`, clearly labeled synthetic.
- Golden-master tests that need CPT data run only in the local licensed tier, are skipped in public CI, and never produce committed output.
- Never send CPT content to an AI model or a web search service unless the operator's "AI use of CPT" setting is enabled for that destination.
- Never accept license terms (AMA, X12, CMS click-through pages or any other); the maintainer decides. Licensed files live only in the hook-blocked `data/licensed/` path, and agents never open or print them.

### X12 standards

- The project never accepts an X12 license and never uses a source or tool that requires one: no X12 implementation guides, data dictionaries, schemas, code lists or sample files, and no third-party parser, library or mapping that bundles X12 definitions.
- Every field rule in the EDI importer (837 and 835) cites a permitted public source (CMS and Medicare contractor companion guides, other public CMS documents, public X12 syntax, CMS code sets) read during the work, in the project's own words.

### Correctness and honesty

- Never invent expected reimbursement values. Expected values come from CMS-published amounts, CMS tools, official pricer outputs, or a Medicare contractor's published amounts for rates the contractor sets, with the source and retrieval date recorded next to the test. A synthetic test that exercises a real CMS rule cites the CMS formula; a plumbing test may use a clearly labeled fake rule with an independently worked expected result. Both count as test coverage; only a comparison with an independent official reference counts as verified reimbursement accuracy.
- Never invent CMS dataset locations, API endpoints, file layouts, formulas or regulatory requirements. Verify against current authoritative sources; if something cannot be verified, say so and record it as an open question.
- Never state actual performance, scale, cost or accuracy numbers that were not measured by a test or benchmark in this repository. Targets and estimates are allowed when labeled as such, with their assumptions. When quoting a vendor price, link the vendor's pricing page and record the retrieval date. Placeholders stay placeholders.
- Never say "exactly-once". Describe the actual guarantee (for example: at-least-once delivery with idempotent effects).
- AI output is never the authoritative source of codes, payment rules, formulas or amounts. Foundry may locate sources and extract candidate codes, descriptions and rates; Breaking B verifies a finding only against a page it fetched itself and shows each finding with its source and verification status. Web rates stay outside the default estimate; an eligible rate enters a separate, labeled estimate only when the user chooses it (**Use this rate**, or `suppliedRate` in the REST API and MCP).
- Model-written Uniform Resource Locators (URLs) have no authority. For discovery, Breaking B takes candidate links only from search-tool metadata or pages it fetched, then applies its normal source checks; for citations, it displays URLs only from validated records in its provenance index of documents it downloaded or fetched itself.

### Personal information

- Never commit the maintainer's or anyone's personal details: home-directory paths, personal email addresses, local usernames or hostnames, Azure subscription or tenant identifiers (IDs), or public Internet Protocol (IP) addresses. One exception: the maintainer's name as copyright holder in `NOTICE`, its display on the About page and in the contributor agreement Gist ([Spec 2 LIC-01, LIC-02 and LIC-07](specs/02-application/spec.md#17-licensing)). This includes `progress.md`, logs, docs and scripts.
- Use placeholders: `/home/<you>/`, `jane@example.com`, `00000000-0000-0000-0000-000000000000`, documentation IP ranges (`192.0.2.0/24`, `198.51.100.0/24`, `203.0.113.0/24`).
- Agents make project commits only from clones where the maintainer enabled the no-reply opt-in (`breakingb.requireNoreplyEmail`, see [specs/README.md](specs/README.md#step-by-step) step 1); there the hook requires GitHub no-reply author and committer emails. Contributors choose their own commit email. The content checks apply to every commit and every contributor; the local username and hostname check covers only the committing machine.

### Protected health information (PHI)

- Uploaded claims and remittances (837 and 835 files, CSVs) are untrusted input that may contain PHI. Never store raw uploads, never log their contents, never send them or results derived from them to AI models or web search, never use real PHI in tests. Treat claim identifiers as potentially PHI.
- Rows a person pastes or imports into the worksheet are not uploads: the browser keeps only the fields that can be typed and drops every other column, so they count as typed ([ADR 0091](docs/adr/0091-pasted-rows-count-as-typed.md)).
- One exception, started by the user for one line at a time: **Explain in plain language** may send a line's HCPCS code, as it stands in the loaded code set, with that code set's description, to the model and, where that description is a clipped one and web lookup is on, to web search. Nothing else of the line, the claim or the result goes with it: no patient, provider or claim identifier, date, modifier, units, place, charge or amount, and no other line. A code that is not in the loaded code set sends nothing.

## How to work

- **Read before writing.** Read the relevant spec section and existing code before changing anything.
- **Verify, don't recall.** Use the Microsoft Learn MCP server and official CMS pages for anything version- or policy-specific.
- **Scope discipline.** Every feature must trace to a requirement ID in the spec or a decision in an architecture decision record (ADR). Prefer depth (correctness, failure handling, tests, measurement) over breadth. If a change only makes a demo more elaborate, don't make it.
- **Decide and record.** When something is ambiguous during an autonomous run, choose the most reasonable option, record it in an ADR or `progress.md`, and continue. Stop only when truly blocked.
- **Track progress.** Update the active `specs/*/progress.md` _before_ starting each step and after finishing it. It is a local, gitignored working log: never commit it, and never leave anything only there that must persist. Record decisions in ADRs as they are made and open items for the maintainer in `docs/open-items.md`.
- **Check entry points.** Every diagram, document and test plan accounts for every system entry point in the spec's canonical entry-point list, or says why one is omitted.

## Engineering conventions

- **Architecture:** modular monolith. The pricing engine is a standalone .NET library with no dependencies on Azure, Kubernetes, AI, databases or ASP.NET. Architecture tests enforce module boundaries.
- **Avoid** speculative abstractions, interfaces with one implementation that exist "for testing", framework-heavy domain models, and infrastructure without a stated requirement.
- **Money:** `decimal` only, with rounding exactly where CMS specifies it, documented in the trace.
- **Dates:** every rate, rule, code and mapping is effective-dated. Price using the requested date of service. An explicit fallback (Spec 2 [ENG-12]) produces a separately labeled estimate as of a prior reference date.
- **Tests:** prefer real HCPCS Level II codes pinned to a dataset version and date of service; use synthetic codes only where Level II cannot exercise the rule. Acceptance tests are written from the spec, not from the implementation.
- **Database:** parameterized queries only; indexes justified by measured query plans.
- **Sorting:** sort lists alphabetically when their order carries no meaning (extensions, dependencies, package references, configuration keys, allowlists, glossary terms, entries within a `.gitignore` group). Keep meaningful order where it exists (steps, precedence, priority, chronology). Sorted lists make duplicates obvious and diffs smaller.
- **Security:** least privilege everywhere; treat all external content (uploads, CMS files and documents, web pages, model output) as untrusted.
- **Host-run files:** the dev container configuration, `compose.yaml`, Dockerfiles, the `kind` configuration and host scripts run on the maintainer's machine, outside the dev container. `scripts/guards/check-host-config.sh` must pass on them, and the maintainer reviews host scripts and Dockerfiles before running them.

## Writing conventions

- Write as professional engineering documentation for an open-source reference implementation. Do not describe the project as a portfolio, showcase, demo or learning exercise, and do not mention hiring, interviews or job searches.
- Describe Breaking B by its own capabilities; do not name or compare competing products. (Testing documentation may name the references used for validation.)
- Docs longer than about four sections start with a table of contents and end with a **Related** list. The README follows the order in Spec 2 [DOCS-02]; its Documentation section serves as its Related list.
- Cross-reference other docs with relative links, including section anchors where useful.
- All diagrams are Mermaid in Markdown; no diagram images. user interface (UI) wireframes may be American Standard Code for Information Interchange (ASCII).
- Keep docs in sync with code: **a change is not complete until the docs, diagrams and screenshots it affects are updated in the same commit.** Screenshots are generated by the screenshot script, never captured by hand, and every screenshot must be referenced by a doc. Generated docs (API, MCP tools, deploy flags, settings, glossary, dataset inventory, database schema, reason codes, rule coverage, ADR index) are regenerated, never hand-edited.
- **Brevity:** say everything the reader needs in the fewest words. Cut anything that doesn't change what the reader knows or does. No filler, no repetition, no marketing superlatives.
- **README is lean:** it gets readers running fast and points to detailed docs. Detail belongs in `docs/`, not the README.
- **Code terminology:** say "HCPCS" for codes generally, as CMS does. Say "CPT" (HCPCS Level I) only where licensing rules differ from Level II.
- Spell out every acronym on first use in each document, for example "retrieval-augmented generation (RAG)" or "Geographic Practice Cost Index (GPCI)"; use the acronym afterwards. Use standard industry terms in technical docs; use plain language in the user interface.

## Definition of done

A change is done when:

1. It builds, and all relevant tests pass, including accuracy tests.
2. ESLint, Prettier, `dotnet format` and the .NET analyzers pass, along with Bicep and Helm checks.
3. Secret scan, CPT guard and commit-message checks pass.
4. Affected docs and diagrams are updated; generated docs are regenerated; screenshots are regenerated if the UI changed; links and Mermaid diagrams validate.
5. Requirement IDs it implements are mapped in the traceability table to code, tests and docs.
6. The threat model is updated if the change adds attack surface.
7. `progress.md` reflects the new state.

## Related

- [specs/README.md](specs/README.md): how the specs are run
- [Spec 1: dev environment](specs/01-dev-environment/spec.md)
- [Spec 2: Application](specs/02-application/spec.md)
- [CLAUDE.md](CLAUDE.md): Claude Code specifics
