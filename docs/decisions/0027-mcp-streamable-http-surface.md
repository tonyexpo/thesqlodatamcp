# ADR 0027 — MCP Streamable HTTP surface

- **Status:** Accepted for implementation (2026-12-22, SQL-13). The owner confirms by merging the delivery PR.
- **Date:** 2026-12-22

## Context

SQL-13 adds the MCP adapter of handoff §11. [ADR 0003](0003-protocol-identity-catalog-libraries.md) pinned
`ModelContextProtocol.AspNetCore` 1.4.1. The handoff fixes seven tools and requires strict input/output schemas, structured
content, Markdown returned as data, Origin protection and a server that survives reconnects and restarts. It leaves open how
the tools are declared, which transport mode is used, how failures are reported and how the two query tools differ.

## Decision

### Transport and lifecycle

- **Streamable HTTP, stateless.** `WithHttpTransport(Stateless = true)` at `/mcp`. The server keeps no session, so a reconnect
  or a restart needs nothing but a new `initialize` (or none at all: every request is self-contained). `GET` and `DELETE`
  create no state and are refused by the SDK. There is no server-initiated traffic in v1 (no notifications, sampling or
  elicitation).
- The endpoint is mapped only with `Features:Mcp=true`. It requires the `GatewayApi` authorization policy: the OAuth token
  validation of [ADR 0024](0024-standalone-oauth.md) with the resource `…/mcp`, and the 401 carries the RFC 9728
  `resource_metadata` pointer. While the control store is not ready the host answers 503 with `Retry-After`.
- **Origin.** The existing `McpOriginPolicy` (Q3-06) is enforced by an endpoint filter before any MCP processing: no `Origin`
  header means a non-browser client and is allowed; a browser origin must match `Mcp:AllowedOrigins` exactly (scheme, host,
  port); the literal `null` origin and unparsable values are always refused with 403. With no configured origin every browser
  origin is refused. Authorization still applies first, so an anonymous call is 401 whatever its origin.
- **Input limits before parsing.** The request body, JSON-RPC envelope included, is capped at `CqmLimits.MaxBytes` plus 16 KiB
  (413 on a declared length, and the server's body-size feature for chunked bodies). The CQM document is then parsed with the
  same strict `CqmJson.Deserialize` and limits as the JSON API. One SDK difference: the SDK has already parsed the JSON-RPC
  `arguments` object, so a duplicated property name inside it resolves to its last value rather than being rejected; the
  resulting document is still validated in full and nothing ambiguous reaches the engine.

### Tools

Seven tools, no tool per table, no tool that accepts SQL. They are declared with the SDK's low-level list/call handlers so
every schema is explicit and strict (`additionalProperties: false`), and every tool carries
`readOnlyHint=true, destructiveHint=false, openWorldHint=false`.

| Tool | Input | Structured output |
| --- | --- | --- |
| `get_reporting_guide` | none | `configured`, `format: markdown`, `guide` (the public guide, or null), `catalogVersion`, `catalogRevision`, `provider`, `generatedAt` |
| `search_catalog` | `query` (1–200), `limit` (1–50, default 20) | ranked matches `kind`, `entity`, `field`, `relationship`, `text`, `score`, `truncated` |
| `describe_entities` | `entities` (1–20 distinct `schema.object`) | fields (canonical and provider type, nullability, keys), relationships, aliases, descriptions, OData availability and entity-set name or the skip reason; `notFound` |
| `get_query_capabilities` | none | provider, CQM version, operators, functions, aggregates, scalar and join types, pagination modes, configured limits |
| `query_data` | a CQM v1 document **without** `groupBy`/`having` (the published schema with those two properties removed) | the compact envelope of handoff §10 |
| `aggregate_data` | the full CQM v1 document | the same envelope |
| `validate_query` | the full CQM v1 document | `valid`, `queryClass`, `entities`, inferred `columns`, `errors` with paths, `warnings` |

- The two data tools are façades over the one engine. A query is validated first (connection-free), and the class decides:
  grouping or aggregates sent to `query_data`, or a plain row query sent to `aggregate_data`, is refused with
  `mcp.wrongTool` and a message naming the right tool, before the source is touched.
- `validate_query` reports a bad query as `valid:false` with its errors (the validation outcome is the answer, not a tool
  failure). `canonical/normalized CQM`, `capability decisions` and `explain_query` stay v2 (`explain_query` was always v2).
- Overlay warnings and catalog narrative never reach the tools: the `CatalogReadView` drops them by design (TS3-02), so
  `describe_entities` has no warnings field in v1.

### Results and errors

- A successful call returns `structuredContent` that conforms to the tool's `outputSchema` and the **same JSON as one text
  block** (MCP clients that ignore structured content still work; the duplication is the cost of compatibility).
- A failure the caller can act on is a tool result with `isError: true` and one text block
  `{"error":{"code","message","retryable","errors":[{path,code,message}],"totalErrors"}}` with the engine's stable codes. It has
  no `structuredContent`. `retryable` is true for source-unavailable, busy, timeout and not-ready. Argument problems use
  `mcp.invalidArguments`. Messages are the library's sanitized text: never SQL, provider text, connection strings or literals.
- Only an unknown tool name is a protocol error (`InvalidParams`). An unexpected exception becomes `server.error` with no
  detail.

### Markdown is data

Tool names, titles, descriptions, schemas and the server `instructions` are static strings in the assembly. Overlay prose
(public guide, entity and field descriptions, aliases) appears only inside tool results. Tests plant instruction-like text in
the overlay and assert it is absent from everything the server advertises and present only in results. The SDK's own tool
auto-discovery is not used, so no attribute-declared description can pick up catalog text.

### Logging

Events 2200–2204 record the tool name, query class, row count, duration, error category/code and catalog revision. Arguments,
literal values, results and Markdown are never logged.

## Consequences

- No resources, prompts, subscriptions or sampling in v1. A resource mirroring the guide is a possible v2 addition (the
  handoff says "when useful"; the tool is mandatory and exists).
- Stateless mode forbids server-to-client requests, which v1 does not need; a future streaming feature would revisit this.
- `outputSchema` plus text duplication doubles the bytes of a result on the wire. Clients that honour structured content
  can ignore the text; the page limit (default 5,000 rows) bounds the cost.
- Interop with a second desktop MCP client remains an owner UAT item (ADR 0017 item 3); the automated evidence uses the
  official SDK client with a real OAuth-issued token.
