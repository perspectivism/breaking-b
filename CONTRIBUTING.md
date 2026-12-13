# Contributing to Breaking B

Thank you for helping. Breaking B prices Medicare Part B services from Centers for Medicare & Medicaid Services (CMS) data, so correctness, licensing and privacy rules apply to every change, whoever or whatever writes it.

## Contents

- [Before you start](#before-you-start)
- [Making a change](#making-a-change)
- [Rules every change follows](#rules-every-change-follows)
- [Contributor License Agreement](#contributor-license-agreement)
- [Commercial licensing](#commercial-licensing)
- [Contacting the maintainer](#contacting-the-maintainer)
- [Related](#related)

## Before you start

- **Bugs and ideas:** open an issue. For a wrong amount, give the code (Healthcare Common Procedure Coding System (HCPCS) Level II only), date of service, location and settings, and the official CMS amount you compared with and where you found it.
- **Security problems:** never in an issue; follow [SECURITY.md](SECURITY.md).
- **Conduct:** everyone follows the [code of conduct](CODE_OF_CONDUCT.md).

## Making a change

1. Develop in the dev container on your machine ([development guide](docs/development.md)).
2. Read the requirement in [`specs/`](specs/README.md) or the architecture decision record (ADR) your change serves; every feature traces to one.
3. Make the change with its tests, and update the docs, diagrams and generated references it affects in the same commit.
4. Run `make check` and fix what it reports. The git hooks run the guards on each commit; never bypass them.
5. Use [Conventional Commits](https://www.conventionalcommits.org/) messages (`feat:`, `fix:`, `docs:` ...): they drive the release notes.
6. Open a pull request against `main` and complete its checklist.

If you work with an artificial intelligence (AI) coding agent, point it at [AGENTS.md](AGENTS.md): its rules bind the agent as they bind you.

## Rules every change follows

The full list is in [AGENTS.md](AGENTS.md#hard-rules). The ones contributors most often meet:

- **No Current Procedural Terminology (CPT) content** anywhere in the repository: no CPT codes, descriptions or modifiers in code, tests, fixtures, docs or screenshots. Use HCPCS Level II codes and modifiers.
- **No X12-licensed material** and no tool that bundles it; electronic data interchange (EDI) field rules cite public CMS sources.
- **No invented amounts or CMS facts.** Expected reimbursement values come from CMS-published amounts or tools, with the source and retrieval date beside the test.
- **No secrets and no personal information**, including protected health information (PHI): tests use synthetic claims only.

## Contributor License Agreement

Before an outside contribution is merged, its author accepts the Breaking B Contributor License Agreement (CLA), once, through the CLA Assistant check on the first pull request. The agreement is based on the Apache-style individual contributor license agreement:

- You keep the copyright to your contributions.
- You grant the maintainer named in [NOTICE](NOTICE) a nonexclusive, perpetual, irrevocable license to your contributions, including the right to sublicense them under terms other than the GNU Affero General Public License (AGPL).
- The maintainer may transfer this grant to a successor.

The agreement's only copy is the GitHub Gist that CLA Assistant shows when you sign; its link is added here when the maintainer publishes it ([open items](docs/open-items.md#manual-steps)).

## Commercial licensing

Breaking B is licensed under `AGPL-3.0-only` ([LICENSE](LICENSE)). The maintainer may offer separate commercial terms for releases the maintainer publishes; ask through the [contact channel](#contacting-the-maintainer).

## Contacting the maintainer

Security reports go through [SECURITY.md](SECURITY.md). For conduct reports and commercial licensing, the maintainer's contact channel is added here once the maintainer provides one ([open items](docs/open-items.md#manual-steps)).

## Related

- [AGENTS.md](AGENTS.md): rules for every change
- [Development guide](docs/development.md)
- [SECURITY.md](SECURITY.md)
- [Code of conduct](CODE_OF_CONDUCT.md)
- [Data licensing](docs/data-licensing.md)
