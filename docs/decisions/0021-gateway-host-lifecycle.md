# ADR 0021 — Gateway host lifecycle, readiness, and trust boundary

- **Status:** Accepted (2026-12-02, after Q3 and Q3b)
- **Date:** 2026-12-02

## Context

Milestone 2 delivered a library-level engine: CQM binding, typing, planning, one-SELECT compilation and
execution. SQL-07 (Milestone 3) turns that into a runnable process for the first time: ASP.NET Core host,
SQLite control store, bootstrap/introspection/validation/activation order, readiness, fail-safe configuration
and the TS-06 host trust boundary. Nothing served at this step may expose catalog data, because
authentication and the adapters arrive in SQL-08 and later.

The step must answer three questions the library could not:

1. Where does startup orchestration live without letting `TheSqlODataMcp.Web` expose the internal merged or
   technical catalog graphs (the TS-01 boundary test inspects every declared member, including
   compiler-generated closure fields)?
2. What do "live" and "ready" mean when the source is down, the overlay is invalid, or the clock rolled back?
3. Which host-level trust defaults close TS-06 (forwarded headers, admin token, public URL, MCP origin)?

## Decision

### Startup pipeline placement and boundary

- `TheSqlODataMcp.Persistence.CatalogStore.CatalogStartupRunner` runs one attempt of the handoff §16
  sequence against a scoped `ControlStoreDbContext` and an `ITechnicalCatalogSource` (Core abstraction).
  It migrates the control store, loads the last active revision, introspects, imports the configured
  overlay (validation needs the physical catalog, so it necessarily follows introspection), merges/
  validates through `CatalogBootstrapCoordinator`, and returns only a
  `CatalogStartupResult` containing a `CatalogReadView`, revision id, entity count, warnings and stable
  error codes.
- `TheSqlODataMcp.Web.Hosting.CatalogStartupService` is a thin `BackgroundService` loop: it owns retry,
  readiness projection and logging, and never declares a member over `MergedCatalog`/`TechnicalCatalog`.
  This is what keeps `CatalogBoundaryTests` meaningful while the host does real catalog work.
- `ITechnicalCatalogSource` lives in Core so a provider (today `SqlServerTechnicalCatalogSource`) can be
  swapped without touching lifecycle code; the SQL Server adapter converts transport failures into
  `CatalogSourceUnavailableException` and never carries the connection string.
- `CatalogBootstrapCoordinator.RunWithOutcomeAsync` was added (with `RunAsync` delegating to it) so the host
  can distinguish "the mode chose not to rebuild" from "a rebuild was attempted and failed validation".
  `CatalogRevisionStore.ActivateAsync` now throws `CatalogActivationRejectedException` (an
  `InvalidOperationException` subclass) for non-monotonic activations, letting the host preserve the last
  valid revision with a stable warning instead of treating a clock rollback as a crash.

### Lifecycle and readiness

- Liveness is served as soon as the host starts. Readiness becomes true only after the control store is
  migrated, an active revision is loadable as a live catalog, the configured source was introspected when
  the mode requires it, and the exposed view is published.
- Transient failures (`source-unavailable`, `control-store-unavailable`) keep liveness up and retry every
  `Catalog:RetrySeconds`. Permanent failures (`catalog-invalid`, `catalog-missing`) stop the loop and keep
  readiness false; they are configuration/data problems, and a hot retry would only burn resources.
- An invalid overlay or merge failure never replaces the last valid revision: the host stays ready on the
  previous revision with `catalog-refresh-failed`. With no active revision it is not ready with
  `catalog-invalid`. A rejected activation keeps the previous revision with `catalog-activation-rejected`.
- `GET /health/live` returns 200 with `{"status":"live"}`. `GET /health/ready` returns 200 with
  `{"status":"ready","catalogRevision":N,"entities":M,"warnings":[…]}` or 503 with the stable reason.
  Both are anonymous, `Cache-Control: no-store`, and deliberately carry no catalog names, field names,
  schemas, warnings text, SQL or secrets. No other endpoint is mapped in this step. A control store that
  cannot be migrated or a source that cannot be reached is retried; a control-store path that is a
  directory is a configuration failure rather than an endless readiness reason.
- Readiness reflects the last successful startup/refresh; continuous source probing and admin-triggered
  refresh belong to SQL-11's status/source-test surface. SQL-08 must check readiness before serving any
  data surface.

### Fail-safe configuration

- All nine sections are bound with unknown-key rejection and validated at startup with
  `ValidateOnStart` plus a defensive factory check. Errors aggregate into
  `GatewayConfigurationException`; messages name the key and never echo a connection string or the admin
  token.
- A missing `DataSource:ConnectionString`, an empty `IncludedSchemas`, a non-Sqlite or in-memory
  `ControlStore` (including URI-form `file::memory:`/`mode=memory` DSNs), a `ControlStore` path that is a
  directory, a configured bootstrap file that does not exist, an unknown bootstrap mode, invalid
  query/oauth limits, and malformed proxy/CIDR/MCP origin entries are fatal at startup.
- `Admin:BootstrapToken` empty or absent disables the administrator surface; there is no default secret.
  A non-empty token must be 32–512 characters and must not be a common placeholder.
- `Hosting:PublicBaseUrl` must be an absolute http(s) origin with no credentials/path/query/fragment;
  plain http is accepted only for loopback or when `Hosting:AllowInsecureHttp` is explicitly enabled for
  development. When forwarded headers are enabled, `PublicBaseUrl` is mandatory.

### Trust boundary (TS-06)

- **Forwarded headers:** ASP.NET Core treats an empty `KnownProxies`/`KnownIPNetworks` list as "trust every
  peer". The host therefore sets `ForwardedHeaders = None` when `Hosting:TrustForwardedHeaders` is false,
  instead of merely clearing the lists. When enabled, it trusts exactly the configured
  `TrustedProxies`/`TrustedNetworks`, uses `ForwardLimit` (default 1) and processes only
  `X-Forwarded-For/Proto/Host`. A direct request that spoofs those headers cannot change scheme/host.
- **Public URL/issuer:** `PublicBaseUrl` is configuration, never derived from a request, so a spoofed
  `X-Forwarded-Host` cannot change an OAuth issuer or protected-resource identifier when those arrive.
- **Admin:** empty token means disabled, with startup logging only "enabled/disabled".
- **MCP origin:** `McpOriginPolicy` is default-deny for browser origins: a request without `Origin` (a
  non-browser client) is allowed; an `Origin` must exactly match a configured origin (normalized
  scheme/host/port); the literal `null` origin and unknown origins are rejected. The empty list trusts no
  browser origin at all. SQL-13 enforces the policy on the MCP endpoint.

## Deliberately out of scope

- HTTP JSON/OData/MCP surfaces, authentication, OAuth, admin UI and source health monitoring (SQL-08+).
- Bootstrap-file watching or hot reload; a changed file requires a restart or a later admin refresh.
- Retention/pruning of historical revisions and multi-caller bootstrap coordination: the host is the only
  caller in v1, consistent with ADR 0014's recorded single-caller limitation and the single-instance
  SQLite constraint.
- Token hashing/storage for admin approval (SQL-09/10/11).
- Fine-grained source error classification (transient connectivity vs permanent login/permission errors)
  and continuous source probing: deferred to SQL-11's status/source-test surface (Q3-03).
- Enforcing `Query:MaxAggregates`: the setting is validated but the CQM limits have no aggregate counter
  yet; it must be enforced before SQL-08 exposes queries (Q3-05, carried over).
- Wiring `McpOriginPolicy` into the MCP endpoint (SQL-13, Q3-06), rejecting unknown top-level configuration
  sections (SQL-16, Q3-07), restricted SQLite file permissions (SQL-09, Q3-09), automatic recovery from a
  corrupt stored revision (SQL-11, Q3-10) and a cleaner operator-facing startup error instead of an
  unhandled options exception (SQL-16, Q3-13).

## Acceptance evidence

Implemented directly by the primary agent. Q3 returned FAIL on `bace3d4` with two P1 (URI-form in-memory
control store accepted; flaky configuration-test gate masking the validation error); both were fixed and Q3b
returned PASS_WITH_MINORS on `91d628e` with no P0/P1. The remaining Q3 P2/P3 are recorded in the deferral list
above and in `backlog.md`/`qa-status.md`; Q3b's five P3 notes were addressed (placeholder rule made reachable,
architecture ordering corrected, empty-schema test made direct, probe dispose hardened, substring memory
detection narrowed).

Local gates on the SQL-07 candidate:

- `dotnet build thesqlodatamcp.slnx --no-restore`: 0 warnings, 0 errors.
- `dotnet test … --filter "Category!=SqlServerIntegration"`: 478 passed (Core 275, Persistence 37,
  SqlServer 115, Integration 50, Protocol 1), including 45 new host/configuration/trust tests; Q3b ran the
  whole non-SQL suite 10 consecutive times and the configuration suite 20 times with no failure.
- Fixture-static spike: 3 passed.
- Real SQL Server (`sql1`, SQL Server 2025): 7 passed (6 previous + 1 host bootstrap test).
- `dotnet format --verify-no-changes` and `eng/verify-markdown-links.sh`: pass.

## Consequences

- The gateway is now a runnable process with honest liveness/readiness and a testable startup sequence, but
  it serves no data until SQL-08+ and no authenticated caller until SQL-09/10. This is deliberate.
- Startup failure modes are explicit and secret-free; operators see a configuration error naming the key, a
  stable readiness reason, or a retry, never a stack trace on an HTTP surface.
- Every future adapter must resolve metadata through `CatalogReadView` and check readiness first (TS-01
  wiring remains targeted at SQL-08/12/13).
- The host trusts exactly the proxies configured; a deployment that forgets the trust list gets forwarded
  headers ignored rather than silently trusted.
- A control-store path whose parent directory does not exist is accepted and retried as
  `control-store-unavailable` rather than rejected at startup: a mounted volume can appear after the process
  starts. Paths that exist but are directories, and non-durable in-memory/URI DSNs, are rejected immediately.
