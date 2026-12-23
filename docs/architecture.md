# Architecture

Plan: [backlog.md](./backlog.md); decisions: [decisions.md](./decisions.md); current state: [status.md](./status.md).

## Status and authority

The complete architectural baseline is [AI Data Gateway — Project Handoff](./AI_DATA_GATEWAY_HANDOFF.md). Its product boundaries, non-goals, security constraints, public contracts, and release sequence are authoritative unless the project owner changes them explicitly.

This document is the concise implementation map. The root-level C# source from the legacy `thesqlodatamcp` proof of concept was removed from `main` after being preserved under the annotated tag `legacy-poc-final-2026-07-18`.

## Target system

`thesqlodatamcp` is a .NET 10 / ASP.NET Core web application. It exposes one read-only query capability through multiple protocol adapters:

```mermaid
flowchart LR
    Clients["AI assistants, agents, Power BI, HTTP clients"]
    Adapters["MCP Streamable HTTP / OData 4.01 / JSON / HTTP QUERY"]
    CQM["Canonical Query Model"]
    Validation["Catalog resolution, validation, limits, capabilities"]
    Provider["SQL Server compiler and executor"]
    Source["Read-only reporting database"]
    Control["SQLite control store"]
    Catalog["Technical catalog + semantic overlay"]

    Clients --> Adapters --> CQM --> Validation --> Provider --> Source
    Control --> Catalog --> Adapters
    Catalog --> Validation
```

Protocol syntax never reaches the provider directly. Every request becomes a versioned CQM document, is resolved against the active catalog, structurally validated and bound, limited, and then compiled into exactly one parameterized `SELECT`.

## Architectural boundaries

### Host and protocols

- ASP.NET Core is the runtime host. SQL-07 adds the controlled startup sequence (SQLite migration, last active
  revision, source introspection, optional overlay import — validation needs the physical catalog — merge/validate,
  atomic activation, exposed catalog) and anonymous liveness/readiness endpoints (ADR 0021).
- SQL-08 adds the JSON adapter in `Protocols/JsonApi` (`GET /api/v1/catalog[/entities/{name}]`, `POST` and `QUERY`
  `/api/v1/query[/validate]`). It sees only `ICatalogSnapshot` (revision plus `CatalogReadView`, published atomically by
  the host) and the `IQueryEngine` seam in Core, implemented by `SqlServerQueryExecutor`. Every route requires the
  `GatewayApi` policy, backed by the OpenIddict validation scheme (401 + `WWW-Authenticate: Bearer resource_metadata=...`
  without a token).
  Errors are Problem Details with stable `urn:thesqlodatamcp:problem:<code>` types (ADR 0022).
- SQL-10 mounts the standalone OAuth server (`/connect/*`, discovery, protected-resource metadata) only when
  `Hosting:PublicBaseUrl` is set (ADR 0024). SQL-11 mounts the backoffice under `/admin` only when an admin bootstrap
  token is configured (ADR 0025); both pass through one gate that answers 503 until the control store is ready.
- Readiness requires a migrated control store, a loadable active revision and, when the bootstrap mode requires it, a
  reachable source. Transient failures retry; invalid configuration or catalogs stay not-ready without a hot loop.
- Forwarded headers are default-deny: when trust is disabled the middleware processes no header at all, because an
  empty ASP.NET Core trust list means "trust every peer"; when enabled only the configured proxies/networks are trusted.
- SQL-12 adds the OData adapter in `Protocols/OData` (ADR 0026): an ODL EDM model built per catalog revision from
  `ICatalogSnapshot` (tables, plus views that carry an overlay `odata.key`), `$metadata`/service document, collection,
  key and `$count` routes under one `GatewayApi` handler at `/odata/{**path}`. Every request becomes one CQM query that is
  round-tripped through the CQM serializer and strict parser (the same structural budgets as the JSON API) before it runs
  through `IQueryEngine`; read-only methods only, server-driven paging with a `limit+1` probe row. Published capability
  matrix: [odata.md](odata.md).
- SQL-13 adds the MCP adapter in `Protocols/Mcp` (ADR 0027) on the official `ModelContextProtocol.AspNetCore` SDK:
  stateless Streamable HTTP at `/mcp`, seven tools with strict input/output schemas, an endpoint filter that applies the
  Origin policy and the body cap before the SDK reads anything, and `GatewayApi` authorization. Tool descriptions and
  server instructions are static; Markdown from the catalog is only ever returned as tool data.
- SQL-15 hardens the host (ADR 0028, [security.md](security.md)): the control store fails closed on key mismatch, newer
  databases and second instances (`<db>.lock`, taken by the key initializer and the catalog startup; `/health/ready` reports a
  stable reason and re-probes the file through a fresh unpooled connection, `/health/live` never depends on the store); a
  last-resort exception middleware gives every route one generic error surface with a trace id; the executor admits queries
  through `QueryAdmission` (bounded queue, wait limit), applies one overall deadline and a byte budget on every column, and maps a
  missing object or column to `execution.sourceSchemaChanged`; `GatewayLogFloor` keeps framework categories at Warning even
  against provider-scoped or longer-category configuration.
- SQL-16 packages it (ADR 0029, [install guide](guides/install.md)): deterministic self-contained `linux-x64`/`win-x64` archives
  (`eng/publish-artifacts.sh`) and a `Dockerfile` + `deploy/docker-compose.yml`, a sample deployment under `deploy/sample/`,
  operator guides under `docs/guides/`, generated `THIRD-PARTY-NOTICES.md`. Configuration failures (unknown top-level section,
  invalid value, unreadable `appsettings.json`) exit with code 78 and a message without stack trace; the control store is put in
  WAL mode inside the migration gate so the catalog startup and the key ring initialiser never race on a clean first start.
  `/health/ready` covers startup and control-store state, not a later source outage.
- `Features:JsonApi|OData|Mcp` switch the adapters on; the host registers them unconditionally and maps only the enabled
  ones. A reflection guard test enumerates every routed endpoint and fails if one outside the reviewed anonymous list
  (health, OAuth protocol routes) lacks authorization (closes Q4c-12).
- JSON and HTTP `QUERY`/`POST` share the same CQM handler.
- GraphQL is post-v1 and must also translate to CQM.

### Query core

- CQM is provider-neutral and strictly versioned.
- The public model cannot represent writes or SQL fragments.
- CQM v1 is implemented in `TheSqlODataMcp.Core.Cqm` as immutable query/expression types with a published strict JSON Schema, a strict deserializer/serializer, and catalog-independent structural validation (ADR 0016).
- `CqmBinder` resolves the root/join sources, field references, select aliases, join relationships, and page/width budgets against one immutable `CatalogSnapshot` (ADR 0019). `CqmNormalizer`/`CqmTypeChecker`/`CqmQueryPlanner` add normalization, typing, analytical shape, and join connectivity (ADR 0020). `SqlServerQueryCompiler` emits one parameterized `SELECT` and `SqlServerQueryExecutor` executes it with read-only ADO.NET, cancellation, concurrency and row/byte budgets (ADR 0020).
- Expressions, joins, aggregates, grouping, ordering, and paging are structural, typed and planned before compilation.
- Unsupported behavior is rejected with stable codes and JSON paths; it is never approximated silently.
- MCP and JSON return compact tabular envelopes with columns once and rows as arrays.

### Catalog

- SQL Server metadata is discovered at runtime using `Microsoft.Data.SqlClient`. A mandatory
  `IncludedSchemas` list and optional `ExcludedObjects` are validated at startup and applied in SQL; foreign keys
  whose target falls outside the exposed catalog are dropped with a named warning (ADR 0018).
- Technical metadata is merged with administrator-authored Markdown and YAML. Provider diagnostics (skipped graph,
  memory-optimized, external and ledger metadata) are carried as deterministic `CatalogWarning` values, and the
  optional administrator `publicGuide` is the only narrative exposed to data clients (ADR 0018).
- Files are bootstrap/import/export artifacts; the active runtime revision lives in the control store.
- Invalid refreshes never replace the last valid revision. Activation timestamps must increase monotonically; a clock
  rollback is rejected before it can create a revision the active-selection query would not choose.
- The internal search index intentionally retains administrative metadata; protocol adapters must resolve catalog
  metadata through `CatalogReadView`, which keeps only exposed entities and relationships whose target is exposed. It
  also rebuilds the physical entity with only exposed-target FKs and omits catalog name/title/description/warnings/
  Markdown, so a default serializer cannot reach a hidden target (post-fix QA TS3-02 (historical, in Git)).
  Adapter wiring remains a Milestone 3/4 gate; the Core boundary itself is tested.
- Foreign keys are relationship hints. Explicit valid join conditions take priority.
- The technical catalog is provider-neutral, preserves physical identifier casing and provider type details, supports keyless views, and has deterministic canonical JSON and a structural SHA-256 hash.
- SQL Server catalog types are normalized and validated in the provider boundary before entering Core. Supported scalar families preserve meaningful provider details; unsupported or user-defined names remain explicit `unknown` values without inferred metadata. CQM binding and type checking reject any reference to an `unknown`-typed field with `cqm.typeUnknown` before planning or execution, so no adapter can read an unbounded value.

### Persistence

- The reporting source is accessed directly through ADO.NET, never through EF Core. Execution is one parameterized
  `SELECT` per operation with a bounded result envelope; a requested total count is a separate controlled query.
- SQLite and EF Core migrations are used only for OpenIddict state, catalog revisions, hashed approval tokens, minimal admin audit, and required cryptographic state.
- Security state (master key, encrypted keys, approval-token hashes, OAuth state, admin audit) is in ADR 0023; stored
  overlay text per activation (`OverlaySources`) and revision retention are in ADR 0025.
- v1 is deliberately single-instance because of SQLite. The host is the only bootstrap caller; administrator catalog
  operations are serialized by the host.

### Identity and security

- Remote data access requires authentication; anonymous users cannot inspect or query the catalog.
- Standalone v1 OAuth uses OpenIddict, authorization code + PKCE, dynamic public-client registration, refresh/revocation, resource indicators, and reference tokens.
- Administrator access is separate (own token login and cookie, server-side sessions, antiforgery) and protects a minimal
  backoffice with no raw SQL box and no token listing; operations are audited with sanitized details.
- The source database identity must be read-only even if application validation fails.
- Identifiers come only from the active catalog and literals are always parameters.
- Timeouts, cancellation, concurrency, row and byte limits, expression complexity, and audit-safe logging are mandatory.

## Target solution boundaries

```text
src/
  TheSqlODataMcp.Core/          Catalog, CQM, validation, abstractions
  TheSqlODataMcp.SqlServer/     Introspection, compilation, type mapping
  TheSqlODataMcp.Persistence/   SQLite, OpenIddict, migrations
  TheSqlODataMcp.Protocols/     MCP, OData, JSON adapters (JSON in `JsonApi/`)
  TheSqlODataMcp.Web/           Hosting, OAuth, admin, health

tests/
  TheSqlODataMcp.Core.Tests/
  TheSqlODataMcp.SqlServer.Tests/
  TheSqlODataMcp.Persistence.Tests/
  TheSqlODataMcp.IntegrationTests/
  TheSqlODataMcp.ProtocolTests/
```

The public product name is final. [ADR 0002](./decisions/0002-dotnet-identifiers.md) defines the corresponding .NET identifier casing; avoid additional projects until a dependency boundary justifies them.

## Legacy proof-of-concept disposition

The former `Program.cs`, `McpTools.cs`, `DqlValidator.cs`, `DatabaseConnector.cs`, settings classes, project file, generated binaries, and tests were not a foundation to harden incrementally:

- they use stdio instead of the target remote Streamable HTTP transport;
- they expose raw SQL conditions and rely on an incomplete blacklist;
- they do not implement OAuth or request authorization;
- their tool discovery is incomplete and their output contracts are unsuitable;
- they do not implement CQM, catalog revisions, OData, JSON API, control store, or operational limits.

The project owner chose to keep this public repository, preserve the final PoC state in `legacy-poc-final-2026-07-18`, and remove the obsolete implementation from `main`. Historical code remains recoverable through the tag and Git history; the QA and handoff documents remain on `main`.

## Implementation baselines

[ADR 0003](./decisions/0003-protocol-identity-catalog-libraries.md) fixes the initial MCP, OData, OpenIddict, Markdown/YAML, and JSON Schema choices validated by executable spikes. [ADR 0005](./decisions/0005-solution-build-and-ci-baseline.md) records their production package placement, the dependency graph, and the shared build and CI policy. [ADR 0006](./decisions/0006-technical-catalog-core-model.md) fixes the initial provider-neutral technical catalog representation and deterministic structural hash. [ADR 0007](./decisions/0007-sqlserver-type-mapping.md) fixes the SQL Server catalog type-mapping and explicit-unknown policy. [ADR 0008](./decisions/0008-sqlserver-introspection-foundation.md) fixes the accepted table/view/column discovery boundary and its real SQL Server regression gate. [ADR 0009](./decisions/0009-sqlserver-relational-metadata-introspection.md) extends that boundary to keys, useful standalone indexes, and ordered foreign-key relationships while retaining one fixed read-only database command, accepted after real SQL Server CI evidence. [ADR 0010](./decisions/0010-semantic-overlay-import-validation.md) adds administrator-authored semantic overlay (Markdown/YAML) import and strict dual-stage validation against the technical catalog, accepted after real CI evidence. [ADR 0011](./decisions/0011-merged-catalog.md) merges that overlay with the technical catalog into a deterministic `MergedCatalog` view, accepted after real CI evidence. [ADR 0012](./decisions/0012-catalog-revision-lifecycle.md) adds the catalog revision lifecycle model (`CatalogRevision`, `CatalogRevisionFactory`) that timestamps and hash-addresses one build attempt, deliberately deferring multi-revision activation, rollback, persistence, and a separate capability type to later Milestone 1 work. [ADR 0013](./decisions/0013-catalog-revision-persistence.md) adds SQLite/EF Core catalog-revision persistence; [ADR 0014](./decisions/0014-catalog-activation-and-bootstrap-modes.md) adds atomic activation, last-valid rollback, and bootstrap modes; [ADR 0015](./decisions/0015-catalog-deserialization-and-search-index.md) adds catalog JSON-to-domain deserialization and the in-memory search index. [ADR 0016](./decisions/0016-cqm-v1-contract.md) adds the versioned CQM v1 contract, its published JSON Schema, strict JSON entry point, and catalog-independent structural validator. [ADR 0017](./decisions/0017-v1-support-matrix.md) records the v1 support matrix; [ADR 0018](./decisions/0018-catalog-exposure-diagnostics-public-guide.md) adds exposure filters, named catalog diagnostics and the public guide; [ADR 0019](./decisions/0019-cqm-binding-snapshot-and-limits.md) adds snapshot-bound CQM resolution and query limits;
[ADR 0020](./decisions/0020-cqm-execution-engine.md) adds normalization, planning, compilation and execution;
[ADR 0021](./decisions/0021-gateway-host-lifecycle.md) adds the host lifecycle, readiness, fail-safe configuration and
the host trust boundary. [ADR 0022](./decisions/0022-json-http-api.md)–[0025](./decisions/0025-protected-backoffice.md)
add the JSON API, control-store security state, standalone OAuth and the protected backoffice.

The SQL Server disposable integration-test infrastructure is accepted in [ADR 0004](./decisions/0004-sqlserver-test-infrastructure.md). Its pinned owned-Testcontainers path, real connection, typed parameterized query, cleanup assertion, and intended GitHub Actions runner have all passed. Future dependency or image upgrades must repeat that evidence without changing the settled product boundaries.

The reusable test catalog begins with a provider-neutral contract under `tests/fixtures/reporting-catalog/`. Provider directories implement the same logical schemas, relationships, views, and deterministic row counts while keeping engine-specific capabilities separate. The SQL Server implementation resets and seeds a fixed test database, exercises supported and deliberately excluded metadata, and drops only that database after the integration run.

The definitive product/repository name and Apache License 2.0 are recorded in [ADR 0001](./decisions/0001-project-identity.md).
