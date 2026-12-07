@AGENTS.md

## Claude Code specifics

- Project settings live in `.claude/settings.json`. Do not weaken them; if a rule blocks legitimate work, record it in the current `progress.md` and continue with other work.
- On the host, Bash runs in the Claude Code sandbox those settings enable; in the dev container the sandbox is off and the container is the only wall ([ADR 0003](docs/adr/0003-container-without-bash-sandbox.md)). On the host, Docker, the pinned Dev Containers command-line interface (CLI) and `scripts/dev/run-tool.sh` run outside it and always ask. The dev container has no Docker; tests that need it run on the maintainer's machine at the `AWAITING_HOST_TEST` stop. From the Spec 1 hand-off, the guard files are write-protected in the sandbox, and edits to them through the file tools ask first everywhere (see `docs/development.md`).
- `.claude/hooks/guard-bash.js` matches command text, so a command that merely mentions hook bypasses is blocked too. Put such text in a file, for example a commit message used with `git commit -F`.
- Use the Microsoft Learn Model Context Protocol (MCP) server (`.mcp.json`, added by Spec 1 D3 and approved once by the maintainer) to verify current Azure, .NET, Azure Kubernetes Service (AKS), Bicep and Foundry details instead of relying on memory. Until it is available, use official web documentation.
- For the independent review at each milestone gate, use a subagent that did not write the code under review.
