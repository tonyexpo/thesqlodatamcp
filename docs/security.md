# Security model and operations

This is the threat model of handoff §20 for the v1 gateway, with the control that answers each threat and the test that
pins it. It describes verified behaviour; anything not enforced is listed under *Known limits*. The decision record is
ADR 0028 (`docs/decisions/0028-hardening-recovery-and-supply-chain.md`).

> Links to decisions, the backlog, status and QA pages resolve in the source repository, not in a release archive.

## Trust boundaries

| Boundary | Trusted side | Untrusted side | Control |
| --- | --- | --- | --- |
| Caller → gateway | Authenticated OAuth client | Every request byte, header, query string, URL | OpenIddict validation, `GatewayApi` policy, input limits before parsing |
| Gateway → SQL Server | Catalog identifiers, typed CQM | Caller values, names, aliases | One parameterized `SELECT`, identifiers only from the catalog, read-only login |
| Operator → backoffice | Bootstrap token holder | Anyone reaching `/admin` | Cookie session, antiforgery, CSP, audit, rate limit |
| Catalog authors → AI clients | Technical catalog | Markdown/YAML prose | Markdown is data in tool results, never in tool descriptions or server instructions |
| Process → disk | Control store + key file | Other local users, backups | Owner-only permissions, AES-GCM at rest, key never in the database |

## Threats

| Threat (§20) | Control | Evidence |
| --- | --- | --- |
| Injection through values | Values are `SqlParameter`s, never text; type and size from the catalog | `SqlServerQueryCompilerTests`, `SqlServerQueryExecutionIntegrationTests`, `CrossAdapterEquivalenceSqlServerIntegrationTests` |
| Injection through names/aliases | Identifiers resolve only against the catalog snapshot; aliases are validated and bracket-quoted | `CqmBinderTests`, `CqmModelTests`, `SqlServerQueryCompilerTests`, `CatalogBoundaryTests` |
| Injection through YAML | Strict deserializer, size/depth/node limits, **aliases and merge keys refused** (a bare anchor that nothing references is harmless and accepted), blank values rejected | `OverlayHardeningTests`, `SemanticOverlayImporterQaTests`, `ResourceIsolationTests` (child process, hard limits) |
| Injection through OData | The library parses; the filter tree is rebuilt into CQM and re-validated, nothing is passed through | `ODataTests`, `ODataFilterSemanticsTests` |
| Accidental writes | No write path exists; the source login has no write rights; one `SELECT` per operation | `CrossAdapterEquivalenceSqlServerIntegrationTests` (least-privilege proof), `ODataTests.EveryWriteOrOtherMethodIsRefusedAsReadOnly`, `JsonApiTests.MethodsAreRestrictedAndQueryCanBeSwitchedOff` |
| Query-amplification DoS | `CqmLimits` before evaluation; page ≤ 5000; `Query:MaxRows`; byte budget; `MaxConcurrentQueries` permits with a **bounded** queue (`Query:MaxQueuedQueries`, default 64) and a wait limit (`AdmissionWaitSeconds`, 10 s, not configurable in v1); one overall deadline; **every column** counts against `MaxResultBytes` (numeric results too) and unknown-typed columns (`xml`, `sql_variant`, `hierarchyid`, spatial, unmapped) are rejected at binding with `cqm.typeUnknown`, so no value bypasses the bounded readers; the command is cancelled when a result is cut short instead of drained; startup rejects `MaxConcurrentQueries` > 100, permits × `MaxResultBytes` > 1 GiB and structural settings above the published CQM/JSON bounds | `CqmInputBoundaryTests`, `CqmTypeAndPlanTests`, `QueryAdmissionTests` (fast tier: queue bound, shedding, cancel, expiry, no leaked permit), `SqlServerQueryExecutionIntegrationTests` (48-way burst, wide numeric budget, mid-stream cut, blocked-query deadline, unknown columns refused), `GatewayConfigurationTests` |
| Registration abuse (DCR) | Per-client-address rate limit (IPv6 by `/64`), a global registration cap (`OAuth:DynamicRegistrationLimit`), clients nobody approved pruned after 15 min, single-flight registration, invisible/placeholder names refused. A client an administrator approved keeps its slot until its token rows age out (7 days) | `OAuthFlowTests.Hardening` (24-way burst: exactly the limit succeeds; approved client kept, idle one reclaimed) |
| Stolen or long-lived tokens, failed revocation | Short access tokens, PKCE, audience limited to this gateway (a token for any of its resources is accepted by every adapter, ADR 0024; a foreign resource is refused), revocation checked on every request, tokens accepted **only from the `Authorization` header** (never query string or form body) | `OAuthFlowTests`, `OAuthFlowTests.Logs` |
| Admin brute force | Constant-time secret comparison, fixed-window rate limit per client address, **every failed sign-in logged**, audited at most once a minute with a count, which slows an anonymous flood of the bounded audit table to one row a minute; weak/predictable bootstrap tokens refused at startup | `AdminBackofficeTests`, `GatewayConfigurationTests` |
| CSRF / clickjacking / XSS | Antiforgery on every state change, `SameSite=Strict`, the session cookie is `Secure` when `PublicBaseUrl` is https, CSP with `form-action 'self'` (consent page adds only the client's redirect origin, rendered as an ASCII/punycode authority), `frame-ancestors 'none'`, HTML encoding; redirect URIs and `PublicBaseUrl` must be ASCII, so no header can carry non-ASCII text | `AdminBackofficeTests`, `OAuthFlowTests.Hardening`, `OAuthFlowTests.LoopbackAndHttpsRedirectUrisAreAccepted`, `GatewayConfigurationTests.InternationalizedPublicBaseUrlIsRefusedAndItsAsciiPunycodeFormIsAccepted` |
| Log and error leaks | Log floor holds framework categories at Warning **whatever the configuration says, including provider-scoped and longer-category rules** (`GatewayLogFloor.Enforce`); structured events carry codes and counts only; public errors use a fixed sentence per code; the exception handler returns a generic problem document with no stack, independent of environment | `GatewayLogFloorTests`, `OAuthFlowTests.Logs` (Trace run over OData, JSON API, OAuth and admin), `McpTests` (MCP Trace run: arguments, rows, Markdown absent), `JsonApiTests`, `ODataTests`, `GatewayExceptionMiddlewareTests` |
| Malicious catalog prose | Semantic Markdown is returned as tool-result data; never part of tool descriptions or server instructions; the MCP adapter names tools and arguments only from fixed vocabularies and bounds caller-supplied names in messages (control characters replaced) | `McpTests`, `PublicGuideTests` |
| Schema drift | Missing object or column (SQL Server 206, 207, 208, 4104, 4121) maps to `execution.sourceSchemaChanged` (503, no object names); the operator refreshes the catalog. Value-driven errors (overflow, conversion, divide by zero) stay `execution.failed` | `SqlServerQueryExecutionIntegrationTests` (real rename, error 207), `SqlServerSourceErrorsTests` (which numbers are drift and which never are) |
| Bad forwarded headers | Forwarded headers honoured only from trusted proxies/networks; invalid configuration fails startup | `GatewayTrustTests` |
| Lost or damaged SQLite / signing state | See *Recovery* | `ControlStoreRecoveryTests`, `SecurityStoreHostTests`, `ControlStoreMigrationTests` |

## Recovery behaviour (control store)

| Situation | Behaviour | `/health/ready` reason |
| --- | --- | --- |
| Database restored without its key file (or with another master key) | Never creates new keys over existing encrypted state; retries so a corrected key file is picked up **without a restart** | `security-key-mismatch` |
| Database written by a newer gateway | Refused permanently, never downgraded or modified | `control-store-newer-than-binary` |
| Second instance on the same store | Refused by an exclusive `<db>.lock` held for the life of the process (v1 is single-instance); the refused instance neither migrates nor activates a catalog, and its key initializer and catalog startup keep retrying, so it becomes ready by itself when the first instance exits | `control-store-in-use` |
| Orphan migration lock (killed migrator, restored backup) | Aged out after the stale-lock window, never stolen while fresh; startup waits and readiness stays `starting` meanwhile | `starting` until cleared |
| File deleted, replaced, corrupt or read-only while running | The probe opens the path afresh (never through pooled connections), reads a table every healthy store has and takes the write lock; readiness flips within a few seconds, liveness stays up, the file is never overwritten | `control-store-unavailable` |
| Disk full | The writing request gets 503 with `Retry-After` and a generic `gateway.storeUnavailable` body with no path or SQLite text; it recovers by itself when space returns. Readiness cannot see this without writing data, so it stays ready | — |
| Write lock held by another writer | Not an outage: the probe treats a busy lock as alive | — |
| Restart | OAuth clients, grants, revocations and signing keys persist | `SecurityStoreHostTests` |

Back up the SQLite file (with its `-wal`/`-shm` files, or after a clean stop) **together with `<db>.keys`** — or keep
`Security:MasterKey` in your secret store. A database without its key is unreadable by design.

## Logging policy

Logged: correlation id, protocol, query class, catalog revision, row count, duration, error category and code.
Never logged: tokens, authorization codes, PKCE verifiers, approval or admin secrets, connection strings, literal filter
values, returned data, Markdown, stack traces in responses. Trace level is **unsupported** for production: the floor keeps
framework categories at Warning, but a deployment that lowers it takes responsibility for its own output. Failures are logged with the exception type; the framework's own
error diagnostics for the control store (SQLite messages, stacks) stay in the operator log and never reach a response.

## Supply chain

NuGet audit runs on every restore (`NuGetAuditMode=all`, level `low`) so a vulnerable direct or transitive package is a
build error. `NuGet.config` maps all packages to nuget.org only. `.github/dependabot.yml` proposes weekly updates.
`eng/verify-supply-chain.sh` in the source repository (not shipped in the archive) restores the solution and the spike
projects with the audit on and lists vulnerable and deprecated packages; a restore needs nuget.org (or a pre-populated
cache) because an unreachable vulnerability feed is a restore error, so an air-gapped build must mirror the feed.
`RepositoryHygieneTests` scans tracked files for secret shapes and pins the `.gitignore` entries.

## Known limits (v1)

- Sessions refresh by sliding expiry; there is no absolute session lifetime. Revoke the client to end a session.
- Dotted identifiers in catalog names are unsupported (TS-09). Hash policy remains ordinal (TS-08).
- No lock files for NuGet restore; versions are pinned centrally and audited instead.
- Kestrel limits are the framework defaults plus the gateway's own body caps.
- One gateway instance per control store, on a local file system: a control store on a network share without working file locking is unsupported.
- Rate limits and the audit's `remote` use the connection address. Behind a reverse proxy with `Hosting:TrustForwardedHeaders` off every caller shares one address, so one anonymous caller can exhaust the token, authorize or login limit for all: configure the trusted proxy so forwarded addresses are honoured.
- The backoffice login audit stands for a burst by one row; attempts after the last row of a burst are only in the log (one line each) until the next failure carries the count.
- Load is bounded and tested at the executor (admission, deadline, byte budget); there is no cross-adapter load test in v1.
