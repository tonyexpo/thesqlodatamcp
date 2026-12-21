# ADR 0022 — JSON/HTTP API contract, deny-by-default access, and the query engine seam

- **Status:** Accepted for implementation (2026-12-21, SQL-08). The wire details below fill the gaps the handoff §12 and the backlog row left open; the owner confirms them by merging the delivery PR.
- **Date:** 2026-12-21

## Context

SQL-08 is the first step that makes the CQM engine reachable over a network. The handoff §12 lists routes, a vendor
media type, `Accept-Query` and Problem Details, but not the negotiation rules, the error vocabulary, the response
shapes of the catalog routes, how access is denied before OAuth exists (SQL-09/10), or how a protocol adapter reaches
the SQL Server executor (Protocols may reference Core only). The pre-step review also found two SQL-05 defects that
became reachable the moment queries are exposed (shared literal parameters, LIKE-safe text matching).

## Decision

### Engine seam and snapshot

- Core defines `IQueryEngine` (`ExecuteAsync` and a connection-free `Validate`), `QueryExecutionResult`,
  `QueryValidationResult` and `QueryClass`. `SqlServerQueryExecutor` implements it; execution and validation share one
  `bind → plan → compile` pipeline, so `/query/validate` can never disagree with `/query` about structure or typing.
- Adapters bind against an `ICatalogSnapshot` (revision id + `CatalogReadView`) obtained once per request from
  `IApiSnapshotProvider`. The host implements it from `GatewayCatalog`, which now stores the snapshot atomically, and
  returns null (HTTP 503 `gateway.notReady`, `Retry-After`) unless readiness is ready.
- `Query:MaxAggregates` is part of `CqmLimits` and enforced by the binder (closes Q3-05) across select, having and
  order by, so every adapter shares the cap.

### Routes and negotiation

| Route | Methods | Result |
| --- | --- | --- |
| `/api/v1/catalog` | GET | revision, provider, `publicGuide`, exposed entities (name, kind, display name, description, field count) |
| `/api/v1/catalog/entities/{name}` | GET | fields (type, nullability, key flag, aliases), key fields, relationships to exposed entities |
| `/api/v1/query` | POST, QUERY | compact result envelope (§10) |
| `/api/v1/query/validate` | POST | `{valid, queryClass, catalogRevision, columns}`; nothing is executed |

- `{name}` is `schema.object`; a hidden and an absent entity return the same 404 body.
- `QUERY` is routed only when `Features:HttpQueryMethod` is true; `POST` is always routed. Other methods get the
  framework's 405 with `Allow`. Every `/api/v1/query*` response carries
  `Accept-Query: application/vnd.ai-data-query.v1+json, application/json`.
- Request `Content-Type` must be `application/vnd.ai-data-query.v1+json` or `application/json` in UTF-8 (otherwise 415).
- Response type: the vendor type when the client lists it in `Accept`, otherwise `application/json` (also for `*/*` and
  no `Accept`). An `Accept` that lists neither is 406. Errors are `application/problem+json`.
- Request bodies are capped at `CqmLimits.MaxBytes` (1 MiB) both by declared length and while reading (413); invalid
  UTF-8 is 400. Parsing then goes through `CqmJson.Deserialize` with the request-boundary guard.
- Every response is `Cache-Control: no-store`.

### Result envelope

The §10 envelope is returned unchanged with two additions: `metadata.catalogRevision` (the control-store revision id)
and a string `metadata.catalogVersion` (the catalog version label, not a number as the handoff example shows).
Values: integers and decimals as JSON numbers, `date` as `yyyy-MM-dd`, `datetime` as ISO local time without offset,
`datetimeOffset` with offset, `time` as `hh:mm:ss[.fffffff]`, `guid` lowercase, `binary` base64, `json` as a string.
`Query:DefaultPageSize` stays unused here because CQM requires `page`; it applies to the OData and MCP adapters.

### Problem Details and status codes

Problem `type` is `urn:thesqlodatamcp:problem:<code>` (the handoff example's `https://gateway/errors/...` URL and
`QRY_*` codes were illustrative; the engine's stable `cqm.*` / `execution.*` codes are the contract). `errors[]`
carries `path`, `code`, `message` (at most 100 entries; `totalErrors` and `truncated` report the real count);
`traceId` is the correlation id. JSON parser and deserializer text is replaced by fixed public messages for
`cqm.jsonInvalid` (malformed) and `cqm.deserializationFailed`.

| Status | Codes |
| --- | --- |
| 400 | `cqm.jsonInvalid`, `cqm.schemaViolation`, `cqm.deserializationFailed` (JSON parser text is never echoed) |
| 404 | `catalog.entityNotFound` |
| 406 / 413 / 415 | `request.notAcceptable` / `request.tooLarge` / `request.mediaTypeUnsupported` |
| 422 | every other `cqm.*`, `compile.*`, `execution.resultTooLarge`, `execution.failed` |
| 499 | `execution.cancelled` (client abort) |
| 503 + `Retry-After` | `gateway.notReady`, `execution.sourceUnavailable`, `execution.busy` (admission wait elapsed) |
| 504 | `execution.timeout` |
| 500 | `server.error` — an unexpected exception; the body is generic and the log carries only the exception type |

`execution.failed` stays 422: it is raised for data-dependent source errors on a caller-chosen query (overflow,
division by a column value). Q2c-03 remains open to give those a more specific `cqm.*` code.

### Deny by default

Every data route requires the authorization policy `GatewayApi` (an authenticated principal). Until SQL-09/10 the only
registered scheme is `GatewayDeny`, which never authenticates and challenges with `401 WWW-Authenticate: Bearer`, so
no data is reachable. SQL-10 replaces the scheme with token validation; the tests prove the success path with a
test-only scheme. Features stay off by default (`Features:JsonApi=false` returns 404).

### Logging

One structured event per query (`Query ok` / `Query rejected` / `Query failed`) with correlation id, protocol, method,
query class, entity count, rows, duration, error category/code and catalog revision. Literals, returned data and
Markdown are never logged; tests assert it.

### Text matching and date truncation (SQL-05 corrections)

- Equal `(type, value)` literals share one SQL parameter, so an expression repeated in `select`, `groupBy`, `having`
  and `orderBy` compiles to identical text (SQL Server error 8120 otherwise).
- `contains`, `startsWith` and `endsWith` compile to an escaped `LIKE ... ESCAPE '\'`: `%`, `_`, `[` and `\` in the
  pattern are literal, trailing spaces are significant, an empty pattern matches every non-null value, and matching
  follows the column collation (usually case-insensitive).
- `dateTrunc` returns `datetime2` (a `datetimeoffset` argument keeps its stored wall-clock time and is typed
  `datetime`), truncates weeks to Monday independently of `@@DATEFIRST`, and cannot overflow for `minute`/`second`.
  Units up to `hour` reference the argument once; `minute`/`second` reference it three times.
- Compile-time size bounds return `cqm.limitExceeded` (HTTP 422) from both `/query` and `/query/validate`: one
  expression at most 65,536 characters, the whole statement at most 1 MiB (checked while it is assembled), at most
  2,000 distinct parameters (SQL Server allows 2,100), and a literal `contains`/`startsWith`/`endsWith` pattern at most
  1,900 characters. A conversion failure of a literal is `cqm.literalTypeInvalid`; any other exception is a 500.

## Consequences

- The JSON surface is complete and tested but unreachable until OAuth exists; that is intentional.
- TS-01 is satisfied for the JSON surface (adapters see only `ICatalogSnapshot`); OData and MCP repeat it.
- `Query:DefaultPageSize`, `MaxRows`-vs-`page` interplay and CORS are not addressed here (no browser client in v1).
- The contract can be revised by a superseding ADR; wire changes after the first release need a new media type version.
