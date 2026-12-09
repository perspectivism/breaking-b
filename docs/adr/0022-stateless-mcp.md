# 0022: Stateless MCP transport

- **Status:** Accepted
- **Date:** 2026-12-09
- **Affected scope:** MCP-01, MCP-03, SCL-01, AI-04; B6, B10

## Context and problem statement

The Model Context Protocol (MCP) server runs in every instance of `BreakingB.Api`, behind one address. Its Streamable HTTP transport can keep a session per client, which needs session affinity, or answer each call on its own. The MCP C# SDK 2.4.1 serves stateless by default, as the protocol revision of 2026-07-28 requires, and a stateless server cannot send requests to the client, such as elicitation (the package's documentation of `HttpServerSessionMode`, read 2026-12-09).

## Considered options

1. Stateless: any instance answers any call
2. Sessions, with affinity at the gateway
3. Sessions for clients that use the initialize handshake, stateless for newer ones

## Decision outcome

Option 1. Breaking B's tools need nothing between calls: a result carries its `bundleId`, and loads are followed by ID. Paid lookups (MCP-01) already need a person to confirm on Breaking B's own page, which the tool result links to; elicitation would only have shown that link, so it is not used.

### Consequences

- Good: no affinity, so instances scale and restart freely.
- Bad: no requests from the server to the client, so no elicitation or sampling. Revisit if a tool needs them.

## Related

- [MCP server](../mcp.md)
- [ADR 0011: sign-in](0011-sign-in.md)
- [API design](../specification/api.md#mcp-tools)
