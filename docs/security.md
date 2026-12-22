# Security model and operations

This is the threat model of handoff §20 for the v1 gateway, with the control that answers each threat and the test that
pins it. It describes verified behaviour; anything not enforced is listed under *Known limits*. The decision record is
[ADR 0028](decisions/0028-hardening-recovery-and-supply-chain.md).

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
| Injection through names/aliases | Identifiers resolve only against the catalog snapshot; aliases are validated and bracket-quoted | `CqmBinderTests`, `SqlServerQueryCompilerTests`, `ProtocolBoundaryTests` |
| Injection through YAML | Strict deserializer, size/depth/node limits, **anchors, aliases and merge keys refused**, blank values rejected | `OverlayHardeningTests`, `SemanticOverlayImporterQaTests`, `ResourceIsolationTests` (child process, hard limits) |
| Injection through OData | The library parses; the filter tree is rebuilt into CQM and re-validated, nothing is passed through | `ODataTests`, `ODataFilterSemanticsTests` |
| Accidental writes | No write path exists; the source login has no write rights; one `SELECT` per operation | `SqlServerBoundaryTests`, `CrossAdapterEquivalenceSqlServerIntegrationTests` (least-privilege proof) |
| Query-amplification DoS | `CqmLimits` before evaluation; page ≤ 5000; `Query:MaxRows`; byte budget; `MaxConcurrentQueries` permits with a **bounded** queue (`Query:MaxQueuedQueries`, default 64) and `AdmissionWaitSeconds`; one overall deadline; the command is cancelled when a result is cut short instead of drained; startup rejects `MaxConcurrentQueries` > 100 and permits × `MaxResultBytes` > 1 GiB | `CqmInputBoundaryTests`, `SqlServerQueryExecutionIntegrationTests` (48-way burst: only success or `execution.busy`, permits all return), `GatewayConfigurationTests` |
| Registration abuse (DCR) | Per-client-address rate limit (IPv6 by `/64`), global cap on unused clients, unused clients pruned after 15 min (approved-but-never-exchanged included), single-flight registration, invisible/placeholder names refused | `OAuthFlowTests.Hardening` (24-way burst: exactly the limit succeeds) |
| Stolen or long-lived tokens, failed revocation | Short access tokens, PKCE, resource-bound audience, revocation checked on every request, tokens accepted **only from the `Authorization` header** (never query string or form body) | `OAuthFlowTests`, `OAuthFlowTests.Logs` |
| Admin brute force | Constant-time secret comparison, sliding rate limit, failed sign-ins audited at most once a minute with a count so the audit cannot be flooded; weak/predictable bootstrap tokens refused at startup | `AdminBackofficeTests`, `GatewayConfigurationTests` |
| CSRF / clickjacking / XSS | Antiforgery on every state change, `SameSite=Strict`, the session cookie is `Secure` when `PublicBaseUrl` is https, CSP with `form-action 'self'` (consent page adds only the client's redirect origin), `frame-ancestors 'none'`, HTML encoding | `AdminBackofficeTests`, `OAuthFlowTests.Hardening` |
| Log and error leaks | Log floor holds framework categories at Warning; structured events carry codes and counts only; public errors use a fixed sentence per code; the exception handler returns a generic problem document with no stack, independent of environment | `OAuthFlowTests.Logs` (Trace run over every adapter scanned for tokens, codes, verifiers, secrets, literals), `ODataTests`, `ControlStoreRecoveryTests` |
| Malicious catalog prose | Semantic Markdown is returned as tool-result data; never part of tool descriptions or server instructions; control characters stripped | `McpTests`, `PublicGuideTests` |
| Schema drift | Source errors 207/208/245/… map to `execution.sourceSchemaChanged` (503, no object names); the operator refreshes the catalog | `SqlServerQueryExecutionIntegrationTests`, `SqlServerSourceErrorsTests` |
| Bad forwarded headers | Forwarded headers honoured only from trusted proxies/networks; invalid configuration fails startup | `GatewayTrustTests` |
| Lost or damaged SQLite / signing state | See *Recovery* | `ControlStoreRecoveryTests`, `SecurityStoreHostTests`, `ControlStoreMigrationTests` |

## Recovery behaviour (control store)

| Situation | Behaviour | `/health/ready` reason |
| --- | --- | --- |
| Database restored without its key file (or with another master key) | Never creates new keys over existing encrypted state; retries so a corrected key file is picked up **without a restart** | `security-key-mismatch` |
| Database written by a newer gateway | Refused permanently, never downgraded or modified | `control-store-newer-than-binary` |
| Second instance on the same store | Refused by an exclusive `<db>.lock` held for the life of the process (v1 is single-instance) | `control-store-in-use` |
| Orphan migration lock (killed migrator, restored backup) | Aged out after the stale-lock window, never stolen while fresh | `control-store-unavailable` until cleared |
| File deleted, replaced or corrupt while running | Readiness flips within a few seconds; liveness stays up; the file is never overwritten | `control-store-unavailable` |
| Disk full / read-only / locked | 503 with `Retry-After`, generic `gateway.storeUnavailable` body with no path or SQLite text; recovers when space returns | `control-store-unavailable` |
| Restart | OAuth clients, grants, revocations and signing keys persist | `SecurityStoreHostTests` |

Back up the SQLite file (with its `-wal`/`-shm` files, or after a clean stop) **together with `<db>.keys`** — or keep
`Security:MasterKey` in your secret store. A database without its key is unreadable by design.

## Logging policy

Logged: correlation id, protocol, query class, catalog revision, row count, duration, error category and code.
Never logged: tokens, authorization codes, PKCE verifiers, approval or admin secrets, connection strings, literal filter
values, returned data, Markdown, stack traces in responses. Trace level is **unsupported** for production: the floor keeps
framework categories at Warning, but a deployment that lowers it takes responsibility for its own output.

## Supply chain

NuGet audit runs on every restore (`NuGetAuditMode=all`, level `low`) so a vulnerable direct or transitive package is a
build error. `NuGet.config` maps all packages to nuget.org only. `.github/dependabot.yml` proposes weekly updates.
`eng/verify-supply-chain.sh` restores the solution and the spike projects with the audit on and lists vulnerable and
deprecated packages. `RepositoryHygieneTests` scans tracked files for secret shapes and pins the `.gitignore` entries.

## Known limits (v1)

- Sessions refresh by sliding expiry; there is no absolute session lifetime. Revoke the client to end a session.
- Dotted identifiers in catalog names are unsupported (TS-09). Hash policy remains ordinal (TS-08).
- No lock files for NuGet restore; versions are pinned centrally and audited instead.
- Kestrel limits are the framework defaults plus the gateway's own body caps.
- One gateway instance per control store.
