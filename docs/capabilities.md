# Capabilities and limits (v1 release candidate)

This page is for operators and integrators. It states what the gateway does, which interfaces it offers and where it
stops. Every name and number below was read from the source at the cited place; where a value is a shipped default it is
shown as a default, because the operator can change it in configuration. Detailed contracts live in their own documents:
[Canonical Query Model](cqm.md), [OData profile](odata.md), [security model](security.md) and the
[operator guides](guides/README.md).

Links to decisions, the backlog, status and QA pages resolve in the source repository; an archive ships only the guides, the
security model, the OData profile, the CQM document, this page and the release notes.

## What the gateway is, and is not

The gateway is a self-hosted, **read-only** data gateway in front of one SQL Server source. It exposes the same data to
AI assistants (MCP), to OData clients and to plain HTTP clients (a versioned JSON query API).

| It is | It is not |
| --- | --- |
| Read-only: no write path exists in any adapter; the operator also provisions a read-only SQL login ([operations guide](guides/operations.md)) | A SQL console: callers never send SQL or SQL fragments |
| One parameterized `SELECT` per operation; caller values are SQL parameters, never query text | A BI platform, ETL tool or data warehouse |
| Catalog-only identifiers: every table, view, column and alias resolves against the active catalog snapshot, never against request text | A schema browser for hidden objects: a hidden or excluded entity answers exactly like a missing one |
| Authenticated: every data route needs an OAuth access token issued by the gateway; `/health/live` and `/health/ready` are the only anonymous status routes; the OAuth endpoints (discovery, registration, authorization, token) and the `/admin` sign-in page must be reachable without a token because they issue one | A multi-instance or multi-source service (one instance, one SQL Server source, one SQLite control store) |

The gateway does not itself enforce read-only at the database. The shipped design relies on the operator giving it a
login without write rights; the least-privilege proof runs against a login that cannot write
(`CrossAdapterEquivalenceSqlServerIntegrationTests`). See [security.md](security.md) and
ADR 0028 (`docs/decisions/0028-hardening-recovery-and-supply-chain.md`).

All three adapters are off by default. The shipped `appsettings.json` sets `Features:Mcp`, `Features:OData`,
`Features:JsonApi` and `Features:HttpQueryMethod` to `false`; the operator enables what is needed. A disabled adapter is
not mounted at all.

## The three adapters and the Canonical Query Model

Every adapter translates its request into one typed **Canonical Query Model (CQM)** document. The shared engine then binds
it against the catalog, type-checks, normalizes, plans and compiles it, and the SQL Server provider executes the single
`SELECT`. Protocol syntax never reaches the provider. The contract is the strict JSON Schema
`src/TheSqlODataMcp.Core/Cqm/Schemas/cqm.v1.schema.json`, described in [cqm.md](cqm.md) and
ADR 0016 (`docs/decisions/0016-cqm-v1-contract.md`).

| Adapter | Enabled by | Endpoint | How a request becomes CQM |
| --- | --- | --- | --- |
| JSON API | `Features:JsonApi` (`QUERY` also needs `Features:HttpQueryMethod`) | `/api/v1/...` | The request body is a CQM document, used as is after strict parsing (ADR 0022, `docs/decisions/0022-json-http-api.md`) |
| MCP | `Features:Mcp` | `/mcp` (Streamable HTTP) | The arguments of `query_data`, `aggregate_data` and `validate_query` are a CQM document (ADR 0027, `docs/decisions/0027-mcp-streamable-http-surface.md`) |
| OData 4.01 (read-only profile) | `Features:OData` | `/odata` | The URL (`$filter`, `$select`, `$orderby`, `$top`, `$skip`, `$count`) is rebuilt into CQM and re-validated; nothing is passed through (ADR 0026, `docs/decisions/0026-odata-read-only-profile.md`) |

Because the three adapters share one engine, a query returns the same rows through every adapter that can express it (OData has no joins, grouping or aggregates).
`CrossAdapterEquivalenceSqlServerIntegrationTests` runs a shared corpus through JSON `POST`, JSON `QUERY`, MCP and OData
against a real SQL Server. Public adapters see the catalog only through `CatalogReadView` (`CatalogBoundaryTests`).

## JSON API

Source: `src/TheSqlODataMcp.Protocols/JsonApi`. Every route requires the gateway's authorization policy and is answered
with `Cache-Control: no-store`.

| Route | Method | Purpose |
| --- | --- | --- |
| `/api/v1/catalog` | `GET` | Catalog summary: `catalogVersion`, `catalogRevision`, `provider`, `publicGuide` (null when none) and the exposed entities (`name`, `kind`, `displayName`, `description`, `fieldCount`) |
| `/api/v1/catalog/entities/{name}` | `GET` | One entity (`schema.object`): fields with canonical type, nullability and key flag, aliases, key fields and relationships. Unknown, malformed and hidden names answer `404 catalog.entityNotFound` |
| `/api/v1/query` | `POST` | Run one CQM query |
| `/api/v1/query` | `QUERY` | Same handler and same result as `POST`; only routed when `Features:HttpQueryMethod` is `true` |
| `/api/v1/query/validate` | `POST` | Bind, type-check and plan a CQM document without touching the source; returns `valid`, `queryClass` (`entity` or `analytical`), `catalogRevision` and the inferred `columns` |

**Media types.** Request bodies must be `application/vnd.ai-data-query.v1+json` or `application/json`, in UTF-8
(otherwise `415 request.mediaTypeUnsupported`). Responses use the vendor type when the client asks for it and
`application/json` otherwise (`406 request.notAcceptable` when neither is acceptable). Query routes advertise
`Accept-Query: application/vnd.ai-data-query.v1+json, application/json`. Errors use `application/problem+json`.

**Response envelope** (shared with MCP `query_data` and `aggregate_data`):

| Member | Content |
| --- | --- |
| `columns` | `name` and canonical `type` of each output column |
| `rows` | Array of arrays, one value per column, in column order |
| `page` | `limit`, `offset`, `nextOffset` (null when no further page is known) and `truncated` |
| `metadata` | `durationMs`, `catalogVersion`, `catalogRevision`, `totalCount` (null unless `includeTotalCount` was requested) |
| `warnings` | Array of strings |

Values are JSON scalars: dates and times as ISO text, GUIDs as text, binary as Base64, non-finite floating-point values as
`null`.

**Problem documents.** Fields: `type` (`urn:thesqlodatamcp:problem:<code>`), `title`, `status`, `detail`, `traceId`,
`totalErrors`, `truncated` and `errors` (`path`, `code`, `message`). At most 100 errors are listed. Public messages are
a fixed sentence per code for execution failures and never echo request fragments or provider text.

| Status | Codes | Meaning |
| --- | --- | --- |
| 400 | `cqm.jsonInvalid`, `cqm.schemaViolation`, `cqm.deserializationFailed` and the codes of the same family | Malformed or contract-violating request body |
| 404 | `catalog.entityNotFound` | Entity not exposed or not present |
| 406, 413, 415 | `request.notAcceptable`, `request.tooLarge`, `request.mediaTypeUnsupported` | Content negotiation or body-size refusal |
| 422 | any other `cqm.*` code, and `execution.resultTooLarge` | Bound against the catalog and rejected (unknown entity or field, type mismatch, limit exceeded, ...); a single row larger than the result budget is `execution.resultTooLarge` |
| 499, 503, 504 | `execution.cancelled`; `execution.sourceUnavailable`, `execution.sourceSchemaChanged`, `execution.busy`, `gateway.notReady`; `execution.timeout` | Execution conditions; `503` carries `Retry-After` (1 s for `execution.busy`, otherwise 5 s) |
| 500 | `server.error` | Unexpected failure; generic body, no stack |

Verified by `JsonApiTests` (for example `PostAndQueryShareOneHandlerAndReturnTheCompactEnvelope`,
`ValidateRunsTheSamePipelineWithoutExecuting`, `EngineFailuresMapToStableStatusesAndCodes`) and by
`JsonApiSqlServerIntegrationTests` against a real SQL Server.

## MCP tools and transport

Source: `src/TheSqlODataMcp.Protocols/Mcp/McpToolCatalog.cs`, `McpToolHandlers.cs`, `McpEndpoints.cs`.

The server name is `thesqlodatamcp`. It exposes **seven tools**, all annotated read-only, non-destructive and closed-world,
each with a strict input and output schema. Tool names, titles, descriptions and the server instructions are static text:
semantic Markdown and other catalog strings reach the model only inside tool *results*, never in tool descriptions or
server instructions (`McpTests.InitializeListsTheSevenToolsWithStrictSchemasAndStaticText`).

| Tool | Purpose | Key limits |
| --- | --- | --- |
| `get_reporting_guide` | Returns the administrator's reporting guide as Markdown data with the catalog revision, or `configured: false` | No arguments |
| `search_catalog` | Ranked search over entity, field and relationship names, aliases and descriptions of the exposed catalog | `query` 1 to 200 characters; `limit` 1 to 50 (default 20); reports `truncated` |
| `describe_entities` | Fields (canonical and provider type, nullability, key flag), keys, relationships, descriptions and OData availability; hidden or unknown names land in `notFound` | 1 to 20 unique names, 3 to 512 characters each |
| `get_query_capabilities` | The provider, CQM version, operators, functions, aggregates, scalar types, join types (`inner`, `left`), pagination modes (`offset`) and the configured limits | No arguments |
| `query_data` | One entity query: selection, filtering, joins, calculated columns, ordering, paging. Rejects aggregates, `groupBy` and `having` | Input is the CQM schema without `groupBy` and `having` |
| `aggregate_data` | One analytical query: grouping, aggregates, joins, filters, `having`, ordering, paging. Rejects row queries without aggregates | Input is the full CQM schema |
| `validate_query` | Checks a CQM document against the catalog without running it: `valid`, `queryClass`, involved entities, inferred columns and every error with its path | Same input as `aggregate_data`; up to 100 errors listed |

Calling the wrong data tool answers the tool error `mcp.wrongTool` before the source is touched
(`McpTests.TheTwoDataToolsRefuseEachOthersQueriesBeforeTouchingTheSource`). `get_query_capabilities` reports the limits
actually configured (`maxRows`, `maxPageSize`, `maxSelectItems`, `maxJoins`, `maxGroupByFields`, `maxAggregates`,
`maxOrderByFields`, `maxArguments`, `maxExpressionDepth`, `maxRequestBytes`;
`McpTests.CapabilitiesPublishTheVocabularyAndTheConfiguredLimits`).

**Results and errors.** A successful call returns structured content that conforms to the tool's output schema, plus the
same JSON as text. A failure the caller can act on is a tool error (`isError`) with `error.code`, `error.message`,
`error.retryable`, up to 100 `errors` and `totalErrors`; the four catalog tools refuse unknown arguments as `mcp.invalidArguments`, while a query tool hands its arguments to the CQM deserializer, whose strict `cqm.*` errors apply. Source failures
are retryable except `execution.sourceSchemaChanged`, which needs the operator to refresh the catalog. Only an unknown tool
name is a protocol error. While no catalog is active, tools answer `gateway.notReady` (retryable).

**Transport.**

| Aspect | Behaviour |
| --- | --- |
| Protocol | MCP over Streamable HTTP at `/mcp`, **stateless**: no server-held session, so a reconnect or a restart needs only a new `initialize` (`McpTests.ReconnectingAndRestartingNeedNoServerSideSession`) |
| Authentication | OAuth access token required on the endpoint; anonymous callers are denied before any tool runs (`AnonymousCallersAreDeniedBeforeAnyToolRuns`) |
| Origin policy | A request without an `Origin` header (a non-browser client) is allowed. A browser `Origin` must match an entry of `Mcp:AllowedOrigins` exactly (scheme, host and port); the default list is empty, so every browser origin is denied with `403`, and the literal `null` origin is always denied (`ABrowserOriginIsDeniedUnlessConfiguredAndTheNullOriginNever`, `WithNoConfiguredOriginsEveryBrowserOriginIsDenied`) |
| Body size | The JSON-RPC request is capped at the CQM byte limit plus 16,384 bytes of envelope (1,064,960 bytes by default). A declared or streamed excess answers `413` before parsing (`AnOversizedRequestIsRefusedBeforeParsing`, `AnOversizedBodyWithoutADeclaredLengthIsRefusedWith413NotAServerError`) |
| Caching | Responses carry `Cache-Control: no-store` |

## OData

With `Features:OData=true` the gateway serves a deliberately small, read-only OData 4.01 profile at `/odata`: service
document, `$metadata` (CSDL XML), entity sets for tables (and for views that carry an overlay key), collection reads with
server-driven paging, entity by key and `/$count`, with `$select`, `$filter`, `$orderby`, `$top`, `$skip` and
`$count=true`/`$count=false`. An option with an empty, missing or blank value (`$filter=`, `$select=%20`, bare `$count`)
answers `400 odata.invalidQueryOption`; it is never silently ignored. Anything outside the profile answers an explicit
`501` with a stable code, and every write method answers `405` with `Allow: GET`; nothing is silently approximated. The
authoritative matrix, including the supported `$filter` functions and defaults, is [odata.md](odata.md); the decision is
ADR 0026 (`docs/decisions/0026-odata-read-only-profile.md`). The Microsoft OData library reader is exercised
automatically (`ODataTests`); Power BI and Excel are owner UAT items.

## Query capabilities

The vocabularies below are the CQM enums (`CqmOperator`, `CqmFunction`, `CqmAggregate`) and `CqmCapabilities`, written
with their wire names.

| Capability | v1 support |
| --- | --- |
| Filters (`where`, `having`) | Operators `and`, `or`, `not`, `eq`, `ne`, `gt`, `ge`, `lt`, `le`, `in`, `notIn`, `between`, `isNull`, `isNotNull`, `contains`, `startsWith`, `endsWith`. `contains`, `startsWith` and `endsWith` match literally (`%`, `_`, `[`, `\` are escaped) and follow the column collation |
| Calculated columns | Operators `add`, `subtract`, `multiply`, `divide`, `modulo`, `negate`; functions `lower`, `upper`, `trim`, `length`, `concat`, `substring`, `year`, `month`, `day`, `dateTrunc`, `round`, `floor`, `ceiling`, `absolute`, `coalesce`. Division by a literal zero is rejected |
| Joins | `inner` and `left`, by explicit `on` condition, by named catalog `relationship`, or automatically when exactly one relationship connects the pair (otherwise `cqm.relationshipAmbiguous` lists the candidates) |
| Grouping and aggregates | `groupBy` and `having`; aggregates `count` (with or without an expression), `sum`, `average`, `minimum`, `maximum`, each optionally `distinct` |
| Ordering | `orderBy` with `asc` or `desc`, by field, expression or output alias |
| Paging | Offset paging only (`page.limit`, `page.offset`); `nextOffset` in the result; optional `includeTotalCount` runs a separate count query |
| `DISTINCT` | `distinct: true` on the projection; its `orderBy` may use only selected expressions or aliases (`cqm.distinctOrderNotSelected` otherwise) |
| Scalar types | `boolean`, `int16`, `int32`, `int64`, `decimal`, `double`, `string`, `guid`, `date`, `time`, `datetime`, `datetimeOffset`, `binary`, `json`; `unknown` columns (`xml`, `sql_variant`, `hierarchyid`, spatial, unmapped) are not usable: any reference fails with `422 cqm.typeUnknown` before execution |
| Temporal literals | Exact, culture-independent grammar; no offset on `datetime`, mandatory offset on `datetimeOffset` ([cqm.md](cqm.md)) |

### Limits and defaults

Request-boundary limits come from `CqmLimits` and are enforced before parsing and schema evaluation. Operator-tunable
values come from `GatewayConfiguration.cs` and the shipped `appsettings.json`; the JSON API, MCP and OData share them.

| Limit | Default | Setting | Notes |
| --- | --- | --- | --- |
| Request body | 1,048,576 bytes (1 MiB) | fixed in `CqmLimits.MaxBytes` | JSON API refuses a larger body with `413 request.tooLarge` |
| JSON nesting depth | 64 | fixed | |
| JSON tokens | 200,000 | fixed | |
| `select` items | 1,000 | fixed | |
| `joins` | 8 | `Query:MaxJoins` | Valid range 0–8 (published schema maximum) |
| `groupBy` expressions | 12 | `Query:MaxGroupByFields` | Valid range 0–12 (published schema maximum) |
| `orderBy` keys | 12 | fixed | |
| Aggregates (select, having, orderBy) | 20 | `Query:MaxAggregates` | Valid range 0–256 |
| Arguments per operator or function | 100 | fixed | |
| Expression nesting | 20 | `Query:MaxExpressionDepth` | Valid range 1–31; the fixed 64-level JSON boundary caps it |
| `page.limit` | 1 to 5,000 | `Query:MaxPageSize` | Valid range 1–5,000 (published schema maximum) |
| Rows reachable by paging (offset + limit) | 10,000 | `Query:MaxRows` | Above it: `cqm.limitExceeded` (`422`) |
| Result size per request | 10 MiB (10,485,760 bytes) | `Query:MaxResultBytes` | Every column counts; a result cut short sets `page.truncated`; a single row above the budget is `execution.resultTooLarge` |
| Query deadline | 60 s | `Query:TimeoutSeconds` | `504 execution.timeout`; the SQL command timeout of the catalog discovery is `DataSource:CommandTimeoutSeconds` (30 s) |
| Concurrent queries | 8 | `Query:MaxConcurrentQueries` | Valid range 1 to 100 |
| Queued queries | 64 | `Query:MaxQueuedQueries` | Valid range 0 to 1,000; more are refused at once as `execution.busy`; wait for a permit is capped at 10 s (not configurable in v1) |
| Buffered result memory | permits x `MaxResultBytes` up to 1 GiB | startup check | Startup fails above it |
| OData page size | 1,000 | `OData:PageSize` | At most `min(Query:MaxPageSize, Query:MaxRows) - 1`; startup rejects larger values |
| MCP `search_catalog` results | 50 | fixed | |
| Access token lifetime | 60 minutes | `OAuth:AccessTokenLifetimeMinutes` | Refresh token 30 days (`OAuth:RefreshTokenLifetimeDays`) |

The server's verdict is authoritative: a client that validates only against the published JSON Schema can accept a
document that a server with tighter limits rejects. `Query:DefaultPageSize` (100) exists in configuration and is
validated against `Query:MaxPageSize`, but CQM requires `page` on every query, so JSON and MCP callers always choose their
own page size.

**What `page` does not bound.** `page` limits returned rows, not source cost. Scans, joins, aggregates and total counts
still consume SQL Server resources; the query deadline and the operator's database-side budgets remain the controls
([cqm.md](cqm.md), ADR 0019 (`docs/decisions/0019-cqm-binding-snapshot-and-limits.md`),
ADR 0020 (`docs/decisions/0020-cqm-execution-engine.md`)). Input-limit behaviour is tested by `CqmInputBoundaryTests`, with
child-process resource oracles in `ResourceIsolationTests`.

## Explicitly unsupported in v1

| Area | State in v1 | Where documented |
| --- | --- | --- |
| Writes | None. No insert, update, delete, DDL or stored-procedure path in any adapter; OData write methods answer `405` | [security.md](security.md), [odata.md](odata.md) |
| Raw SQL | Callers cannot send SQL or SQL fragments; identifiers come only from the catalog | ADR 0016 (`docs/decisions/0016-cqm-v1-contract.md`) |
| OData navigation and `$expand` | Not supported (`501`); relationships are available through CQM joins on MCP and JSON | [odata.md](odata.md) |
| OData `$batch`, `$ref`, property and `$value` access, `$search`, `$apply`, `$compute`, `$levels`, `$id`, `$deltatoken`, `$entity`, `$skiptoken`, parameter aliases | Not supported (`501`) | [odata.md](odata.md) |
| OData actions, functions, singletons, enums, spatial types | The model declares none, so a route naming one is `404 odata.notFound` (and `has` is always `400`); a request for the path `/odata/$entity` is also `404` | [odata.md](odata.md) |
| OData entity sets without a usable key | An entity is an OData set only if it has a primary key (or an overlay `odata.key`) whose fields are all non-nullable and not of type unknown, json, binary or double. Keyless tables and views, and entities with a nullable or unsupported key, are skipped; they stay queryable over MCP and JSON | [odata.md](odata.md) |
| Other join types, keyset paging | Only `inner` and `left` joins and offset paging | `CqmCapabilities` |
| MCP resources, prompts and sessions | Tools only; stateless | ADR 0027 (`docs/decisions/0027-mcp-streamable-http-surface.md`) |
| Multi-instance or replicated deployment | Single instance on a local file system; a second instance on the same control store is refused | [security.md](security.md), [guides/operations.md](guides/operations.md) |
| External identity providers | Standalone OAuth only; no OIDC, Entra ID or managed identity | [guides/oauth-setup.md](guides/oauth-setup.md) |
| Control store other than SQLite | Not supported | `docs/architecture.md` |
| Sources other than SQL Server | Not supported; SQL Server 2019, 2022 and 2025 are the supported versions, and only 2025 is version-tested | ADR 0017 (`docs/decisions/0017-v1-support-matrix.md`) |
| Implicit exposure of `dbo` | None: `DataSource:IncludedSchemas` must name at least one schema | ADR 0017 (`docs/decisions/0017-v1-support-matrix.md`) |
| Rate limits behind a proxy | Rate limits use the connection address; trusted proxies must be configured | [security.md](security.md) |

Planned for later releases, and not part of v1 (see the Post-v1 section of `docs/backlog.md`): OData navigation,
an explain facility, external OIDC, a SQL Server control store and multi-replica foundations (v2); OData analytics, Entra
ID, managed identity and keyset paging (v3); further database providers and read-only GraphQL preview (v4 and later).

## What is verified, and what is not

Evidence is automated where a test would fail if the behaviour broke, and owner UAT where only a person with real devices,
clients or hosts can judge. The current gate counts and the pending UAT list are in `docs/status.md`; the
[guides](guides/README.md) state per page what was verified.

| Claim | Evidence | Not proven by it |
| --- | --- | --- |
| Data routes and tools deny anonymous callers | `JsonApiTests.EveryDataRouteDeniesAnonymousCallersAndLeaksNothing`, `McpTests.EveryMcpEndpointRequiresAuthorization` | Behaviour with real OAuth tokens per resource over HTTPS (owner UAT) |
| JSON `POST` and `QUERY` share one handler | `JsonApiTests.PostAndQueryShareOneHandlerAndReturnTheCompactEnvelope` | Third-party HTTP clients that do not support `QUERY` |
| JSON, MCP and OData return equivalent results | `CrossAdapterEquivalenceSqlServerIntegrationTests` | Equivalence for queries outside the corpus |
| Source login needs no write rights | `CrossAdapterEquivalenceSqlServerIntegrationTests` (least-privilege proof) | A production login; the operator provisions it |
| Input limits apply before parsing | `CqmInputBoundaryTests`, `JsonApiTests.OversizedBodiesAreRejectedBeforeParsing`, `McpTests.AnOversizedRequestIsRefusedBeforeParsing` | The MCP and JSON read-time body cap on real Kestrel is proven by the artifact smoke, not by a unit test (open finding S16-BODY) |
| Catalog text never becomes tool descriptions or instructions | `McpTests.InitializeListsTheSevenToolsWithStrictSchemasAndStaticText`, `McpTests.TheReportingGuideIsReturnedAsInertData` | Model behaviour once it reads a result |
| Real MCP client and real OData client (Power BI, Excel) | Owner UAT, listed in `docs/status.md` | Not yet evidenced automatically |
