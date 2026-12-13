# Security policy

How to report a vulnerability in Breaking B privately, and what to leave out of a report.

## Reporting a vulnerability

Do not open a public issue, discussion or pull request for a vulnerability. Report it privately through GitHub's [private vulnerability reporting](https://docs.github.com/en/code-security/security-advisories/guidance-on-reporting-and-writing-information-about-vulnerabilities/privately-reporting-a-security-vulnerability):

1. Open the repository's **Security** tab.
2. Select **Report a vulnerability**.
3. Describe the problem and submit the report.

Only the maintainer and you see the report and the conversation that follows. A fix is published as a GitHub security advisory with the release that contains it.

## What to include

- The version, from the About page or `GET /api/about`, and how it was deployed (Azure, Helm or Docker Compose).
- The entry point affected, such as the web app, the Representational State Transfer (REST) application programming interface (API), the Model Context Protocol (MCP) server, an upload or data ingestion, and the steps that show the problem.
- What an attacker gains.

Never include real patient data (protected health information), Current Procedural Terminology (CPT) content, secrets, keys or tokens. Use synthetic claims and Healthcare Common Procedure Coding System (HCPCS) Level II codes, as the project's tests do.

## Supported versions

Fixes go into the latest release. Upgrade to it before reporting, if you can.

## Related

- [Threat model](docs/security/threat-model.md)
- [Access control](docs/security/access-control.md)
- [CONTRIBUTING.md](CONTRIBUTING.md)
