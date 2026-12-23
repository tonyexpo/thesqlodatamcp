# Changelog

## [Unreleased]

### Fixed
- Post-RC QA fixes (2026-12-23, PR #21, fix candidate `366e203`, follow-up `2a52fc2`): independent QA of the merged RC found one P1 and three
  P2 defects, fixed with regression tests. Unknown-typed catalog columns (`xml`, `sql_variant`, `hierarchyid`, spatial,
  unmapped) are rejected with `cqm.typeUnknown` in every query position before the executor can read them outside the
  bounded byte budget (Core binder/type checker, JSON API, real-SQL test). OData system query options with an empty,
  missing or blank value (`$filter=`, `$select=%20`, `$orderby=`, bare `$count`, `$top=`, `$skip=`, and plus-only/`%2B`
  values) answer `400 odata.invalidQueryOption` instead of being silently ignored; `$select=*`, `$select=+Name` and
  `$count=false` remain valid. Startup validation refuses `Query:MaxPageSize` above 5,000, `Query:MaxJoins` above 8,
  `Query:MaxGroupByFields` above 12 and `Query:MaxExpressionDepth` above 31 (the reachable bound under the fixed 64-level
  JSON guard), while `OData:PageSize` stays below `min(MaxPageSize, MaxRows)`. Dynamic registration refuses non-ASCII
  redirect URIs and startup refuses a non-ASCII `Hosting:PublicBaseUrl` (punycode accepted); OAuth issuer/challenge URLs
  and the consent CSP render an ASCII authority only, and a non-ASCII authorize `redirect_uri` is refused directly before
  consent or a redirect header, so an IDN value cannot raise a 500 on `/connect/authorize`. Docs and guides were realigned
  after the PR #13 merge (status/QA/changelog/release record, Q3-07/Q3-13 states, troubleshooting disk-full wording,
  archive links to repository-only scripts/paths, archive guide references, `appsettings.json` `MaxQueuedQueries`, sample
  reader password quoting, install overlay ordering, client matrix references, ADR 0029 row) and the WC-06…WC-12 P3s
  were recorded as post-v1 deferrals. QA: initial post-RC round FAIL (WC-01 P1 + WC-02/03/04 P2 + P3/docs); fix-candidate
  round on `366e203` PASS_WITH_MINORS (no P0/P1; QA-R1-01 plus-only option and QA-R1-02 test coverage fixed in
  `2a52fc2`); final delta QA on `963a6e2` PASS_WITH_MINORS (no P0/P1; QA-R2-01…05 P3 fixed in the final commit). Gates on
  the final code: build 0 warnings/0 errors, 1,092 non-SQL pass (Core 293, Integration 543, Persistence 82, Protocol 1,
  SqlServer 173), real SQL 26/26 on local SQL Server 2025 17.0.5075.4 serialized, fixture-static 3,
  format/links/supply-chain/notices clean. Dependabot PRs: the six major bumps were closed with reasons; the minor/patch
  group #16 was merged after the baseline/notices update below.
- Post-RC merge and Dependabot #16 (2026-12-23): PR #21 merged into `main` as `8012cfc`; Dependabot #16 merged as
  `f18f8e9` with follow-up `d37c1b8` updating `ScaffoldConfigurationTests` exact-version baselines, regenerating
  `THIRD-PARTY-NOTICES.md`, and suppressing OData 8.x `Edm.Date`/`TimeOfDay` obsolescence warnings with ODL 9 migration
  notes (JsonSchema.Net 7.4.0, Markdig 0.45.0, AspNetCore.OData 9.7.1, EF Core 10.0.16, OpenIddict 7.10.1, MCP 1.4.2,
  Testcontainers.MsSql 4.17.0, xunit runner 3.1.5). Gates on `d37c1b8`: build 0 warnings/0 errors; 1,092 non-SQL pass
  (Core 293, Integration 543, Persistence 82, Protocol 1, SqlServer 173); real SQL 26/26 on local SQL Server 2025
  17.0.5075.4; fixture-static 3; format/links/supply-chain/notices clean. No open PRs. Owner decision D-04: direct merges
  without the PR workflow and UAT deferred until the end of development.
- Milestone 6 / SQL-17 (2026-12-22, release candidate `1.0.0-rc.1`, frozen commit `aafee77`, merged as PR #13 `fb26c1f` on 2026-12-23): the capability
  reference (`docs/capabilities.md`), release notes, client and security matrix and the release-candidate record with the §29
  crosswalk. The archives now ship the capability reference and the release notes, and the artifact smoke checks that the shipped
  pages exist. New tests: audience enforcement at the protected endpoints (with a foreign audience and with another public
  address), the OData refusals of `$levels`, `$id`, `$deltatoken`, `$entity`, `$value` and aliases, a separate YAML + Markdown
  bootstrap pair through configuration, and hostile text literals on real SQL Server that leave the source unchanged.
  `docs/odata.md` and `docs/security.md` were corrected where they disagreed with the code (`$entity` path, `has`, the audience
  is the whole gateway).
- Milestone 6 / SQL-16 (2026-12-22, ADR 0029, code `ce7e067`, merged in PR #13 `fb26c1f` on 2026-12-23): packaging. `eng/publish-artifacts.sh` builds
  deterministic self-contained `linux-x64` (`.tar.gz`) and `win-x64` (`.zip`) archives with the sample, the guides, licence,
  third-party notices and both runtime notice files; a `Dockerfile` and `deploy/docker-compose.yml` (read-only root, no
  capabilities, loopback port, `sample` profile with a throwaway SQL Server); a systemd unit and Windows launcher. The sample
  database (`deploy/sample/`) is read through a `SELECT`-on-schema login with the audit table denied, covered by a real-SQL
  test; `eng/smoke-artifact.sh` runs install, restart, same-version upgrade, restore to another directory, key loss and an
  online-backup restore against real SQL Server, plus oversize bodies on real Kestrel. Operator guides in `docs/guides/`.
  Unknown top-level configuration sections are refused (Q3-07), configuration failures exit with code 78 and no stack trace
  (Q3-13), `THIRD-PARTY-NOTICES.md` is generated and checked (SC-07), stray key temp files are removed (REC-10 half), and a
  clean first start logs no error (WAL enabled inside the migration gate; the Data Protection warm-up that read a missing table
  is removed). Undeclared-length MCP bodies now answer 413 instead of 500 (Q4c-06).
- SQL-16 QA: round 1 (`66265cd`) found two P1 (unquoted systemd `Environment=`, hygiene test red on `.env.example`) and P2s, fixed
  in `a9f5f6b`; round 2 (`a9f5f6b`) found no P0/P1; its first-start race is fixed in `ce7e067`. Gates on `ce7e067`: 1,044
  non-SQL, 3 fixture-static, 24/24 real SQL, artifact smoke 114 checks. Docker, Windows and a version upgrade are owner UAT.
- Milestone 6 / SQL-15 (2026-12-22, ADR 0028, code `8cfccdb`, merged in PR #13 `fb26c1f` on 2026-12-23): hardening of the finished gateway. The control
  store now fails closed: a database with encrypted state is never given new keys (`security-key-mismatch`, recovered without a
  restart when the right key file returns), a database from a newer gateway is refused untouched, a second instance is refused by
  `<db>.lock` in both the key initializer and the catalog startup (and becomes ready by itself when the first exits), and
  `/health/ready` probes the store through a fresh connection (read, write lock) so a deleted, replaced, corrupt or read-only
  file flips readiness. One error surface (`UseGatewayExceptionHandling`): generic `500`/`503` problem documents with a trace id,
  no stack or provider text, request faults left to Kestrel. Load is bounded (`QueryAdmission` with a bounded queue, one overall
  deadline, byte budget on every column, startup caps on permits × result budget). Source errors map to stable codes
  (`execution.sourceSchemaChanged` only for a missing object or column). Logs: a floor holds framework categories at Warning
  whatever the configuration says, bearer tokens are read only from the `Authorization` header, every failed backoffice sign-in
  is logged. OAuth/admin: client-address rate keys (IPv6 `/64`), registration gate and prune, `SanitizeName`, bootstrap-token
  entropy, cookie and CSP policy. YAML aliases and merge keys are refused. Supply chain: NuGet audit on restore with source
  mapping, Dependabot, `eng/verify-supply-chain.sh`; YamlDotNet 18.1.2 clears NU1903. New `docs/security.md`.
- SQL-15 QA: round 1 (`9a86868`) and round 2 (`5395602`) found no P0/P1; the confirmed P2s were fixed with regression tests and
  the 5 + 5 surviving mutants are recorded. Closes TS-05/10, OD-SEC-01, T2-06, T2-10, Q2c-03 (`cqm.distinctOrderNotSelected`),
  QA8-04 and REC-09. Gates on `8cfccdb`: 1,020 non-SQL, 3 fixture-static, 23/23 real SQL.

- Milestone 5 (2026-12-22, SQL-12…14, ADRs 0026–0027, code `a5afc5c`): read-only OData 4.01 profile (runtime EDM from the
  exposed catalog, service document, CSDL `$metadata`, collection/key/`$count` routes, `$select $filter $orderby $top $skip
  $count`, server-driven paging with `@odata.nextLink`, published capability matrix in `docs/odata.md`, explicit 4xx/501 for
  everything else); MCP Streamable HTTP adapter on the official SDK (stateless, seven tools with strict input and output
  schemas, structured content plus text, errors as `isError` results, Origin policy and body cap before the SDK, Markdown
  only as data); cross-adapter equivalence corpus (JSON POST/QUERY, MCP, OData) over real SQL Server and a least-privilege
  proof with a throwaway `db_datareader` login (writes, DDL, EXEC and privilege statements fail; table fingerprints
  unchanged). Closes TS-01 wiring, Q3-06 and Q4c-12 (guard over every routed endpoint with all adapters on).
- M5 QA: round 1 found one P1 (a bare Boolean `$filter` produced invalid T-SQL), fixed with regression tests together with
  n-ary and/or flattening, `$count` content negotiation, TimeOfDay precision, the JSON structural budgets applied to
  OData queries and OData page-size validation only when the adapter is on. Round 2 PASS_WITH_MINORS. Gates: 909 non-SQL,
  3 fixture-static, 18/18 real SQL; P2/P3 remainders are in the backlog.
- Milestone 6 delivery merged (2026-12-23): PR #13 (`fb26c1f`) merged SQL-15…SQL-17 into `main`, followed by an
  independent post-RC QA round and PR #21 fixes. Seven Dependabot PRs were triaged: six major versions closed with
  reasons, the minor/patch group remains for owner validation.
- Milestone 4 (2026-12-21, SQL-09…11, ADRs 0023–0025, code `b3d191f`): control-store security state (master key and
  HKDF purpose keys, AES-256-GCM `SecretBox`, encrypted signing and Data Protection keys, hashed approval tokens, bounded
  admin audit, WAL and stale-lock-safe migration, file permissions); standalone OAuth with OpenIddict (authorize, token,
  public-client dynamic registration, revocation, discovery, protected-resource metadata, S256 PKCE, reference tokens,
  single-use refresh, consent page with antiforgery, per-IP limits, 503/404 gate); protected backoffice under `/admin`
  (separate token login, 30-minute server-side sessions capped at 10, SameSite=Strict cookie, antiforgery and body caps on
  every POST, source test, approval tokens, OAuth revocation, overlay validate/activate, refresh, recover, rollback, export,
  prune, sanitized audit) and permanent source-failure classification (`source.loginFailed`, `source.permissionDenied`) with
  a three-attempt grace in the startup loop. The JSON API now authenticates through OAuth.
- Overlay text follows the active revision (table `OverlaySources`, one row per activation or marker), so restart, refresh
  and rollback cannot undo an administrator's hiding overlay. Revision retention (`PruneRevisions`, floor 3) closes
  ADR-0014-LIM. Gates: 718 non-SQL, 3 fixture-static, 16/16 real SQL; QA checkpoint 1 (SQL-09/10) and checkpoint 2
  (SQL-11) PASS_WITH_MINORS after three rounds each; one P1 (restart dropped the uploaded overlay) and the P2s found
  were fixed with regression tests; P2/P3 remainders are in the backlog.

### Changed
- NU1903 (2026-12-21): `Microsoft.IdentityModel.Tokens` (via OpenIddict) pulled `Microsoft.Bcl.Cryptography` 10.0.2, which
  NuGet audit flags (GHSA-jhxf-6qff-p2jg) and warnings-as-errors turned into a restore/build failure. Central
  transitive pinning is enabled and `Microsoft.Bcl.Cryptography` is pinned to 10.0.16; the audit stays on. A test
  asserts the pin.
- SQL-05 corrections (2026-12-21): equal literals now share one parameter (grouped/aggregate queries with a repeated
  literal no longer break at SQL Server); `contains`/`startsWith`/`endsWith` compile to escaped `LIKE ... ESCAPE`
  (wildcard characters and trailing spaces match literally); `dateTrunc` is exact (Monday-anchored week, minute and
  second anchored on the value's own date, `datetimeoffset` typed as `datetime`); compiled SQL is bounded per
  expression (64 K characters), per statement (1 MiB) and per parameter count (2,000), the text pattern is capped
  at 1,900 characters, and non-finite double literals are rejected. All map to stable `cqm.*` errors.
- Q3-05 closed: `CqmLimits.MaxAggregates` (default 20) is enforced in the binder across select, having and orderBy and
  mapped from `Query:MaxAggregates`. `SqlServerExecutionOptions.AdmissionWaitSeconds` (default 10) returns
  `execution.busy` instead of waiting forever for a permit.
- SQL-07 merged as PR #8 (`a5d693b`, 2026-12-02) after Q3b/Q3c PASS_WITH_MINORS; `main` now carries the runnable
  host. SQL-08 and the rest of Milestone 3 remain blocked until the owner explicitly authorizes them.
- GitHub Actions automatic CI disabled (2026-12-02, D-03): the owner's Actions minutes are exhausted, so
  `.github/workflows/ci.yml` now runs only on manual `workflow_dispatch`; pushes and pull requests no longer start
  CI or consume minutes. Local adversarial gates remain the oracle and GitHub CI runs only on owner request. PR #5
  updated.
- QA0 and M2 delivery (2026-11-30): independent review of `d51c117` (Phase A′ + SQL-01c) returned
  PASS_WITH_MINORS — no P0/P1, 380 non-SQL and 3 fixture-static tests, real SQL 2/2 only when serialized
  (QA8-01). QA8-01…05 are deferred in [qa-status.md](qa-status.md) and [backlog.md](backlog.md). The owner
  approved the SQL-00 defaults and a local-only M2 delivery: adversarial QA every four development steps,
  push and PR at each QA, no GitHub Actions, owner merges between checkpoints (D-02).
- Test tiers (2026-11-18): owner-decided test tiers in the shared workflow: fast CI (build, lint, unit, smoke) on every PR and push, docs-only included;
  targeted slow tests only for the areas a step changes; full E2E/UX, performance and device suites as explicit
  milestone `Gates` in `backlog.md`. Core block and `workflow-playbook.md` updated.
- Portable workflow playbook (2026-11-18): added `docs/workflow-playbook.md`, identical in every owner repository
  (new-project setup, migration, templates, rationale); the `AGENTS.md` core block points to it. `.gitignore` now
  excludes `artifacts/`.
- Workflow and documentation alignment (2026-11-17): `AGENTS.md` adopts the shared owner workflow (per-step
  same-model adversarial QA sub-agent, P0–P3, PR delivery per range, milestone UAT). Canonical docs are now
  `status.md`/`status.html`, `backlog.md` (absorbs roadmap, SQL-00–17 plan and work queues), `decisions.md` (index of
  `decisions/`), `qa-status.md`. Removed the technical-lead skill, `development-state.md`, roadmap, delivery plan,
  dated QA reports and queues (kept in Git history); retired `main-qa` (tag `archive/main-qa-2026-11-09`).

### Added
- SQL-08 (2026-12-21): JSON/HTTP slice (ADR 0022). `IQueryEngine` seam; atomic catalog snapshot (revision + view);
  deny-by-default `GatewayApi` policy (401 until SQL-09/10); `GET /api/v1/catalog`, `GET /api/v1/catalog/entities/{name}`,
  `POST` and `QUERY /api/v1/query` on one handler, `POST /api/v1/query/validate`; vendor media type
  `application/vnd.ai-data-query.v1+json` or `application/json`; `Accept-Query`; bounded body reads with strict UTF-8;
  Problem Details with stable codes, at most 100 errors plus `totalErrors`/`truncated`, no echo of caller text, generic
  500; hidden and absent entities are indistinguishable; `Features:JsonApi` and `Features:HttpQueryMethod` switches.
  TS-01 is closed for the JSON surface. Local gates on `83b12f4`: 531 non-SQL, 3 fixture-static, 11/11 real SQL
  (serialized); QA Q4 FAIL, Q4b FAIL, Q4c PASS_WITH_MINORS. The local SQL Server oracle for this delivery was a
  SQL Server 2025 instance installed in the cloud session.
- SQL-07 (2026-12-02): runnable ASP.NET Core host with startup-only validation of all nine configuration sections,
  SQLite control-store migration, last-active-revision loading, optional overlay import, source introspection,
  atomic activation through `CatalogBootstrapCoordinator`, exposed-catalog publication and anonymous
  `GET /health/live` / `GET /health/ready`. Readiness is false while starting, retries transient source/control-store
  failures, preserves the last valid revision on invalid bootstrap or clock rollback, and never hot-loops on invalid
  configuration. TS-06 is closed: forwarded headers are default-deny with an explicit proxy/network list,
  `PublicBaseUrl`/TLS are validated, an empty admin token disables the administrator surface, and `McpOriginPolicy`
  is default-deny (endpoint wiring in SQL-13). ADR 0021 records the lifecycle, the trust boundary and the deferrals.
  Local gates: 478 non-SQL (10 consecutive runs), 3 fixture-static, 7/7 real SQL on `sql1`; Q3 FAIL (2 P1),
  Q3b PASS_WITH_MINORS on `91d628e`.
- S5–S8 (2026-12-02): CQM normalization and type inference (`CqmNormalizer`, `CqmTypeChecker`, capabilities);
  analytical/join planning (`CqmQueryPlanner`); one-SELECT SQL Server compiler with typed parameters, escaped catalog
  identifiers, controlled total count and portable `dateTrunc`; ADO.NET executor with read-only queries, cancellation,
  concurrency permits, row/byte budgets and the compact envelope. Local gates: 426 non-SQL, 3 fixture-static, 6/6 real
  SQL on `sql1`. Q2 (2026-12-02) returned FAIL: default ordering on grouped/distinct queries, `dateTrunc` on
  `time`, and eight typing/limit defects; fixed in `c9261c0`. Q2b found a remaining DISTINCT/order failure and an
  unresumable oversized-row page; both fixed in `352f0e5`. Q2c PASS_WITH_MINORS (433 non-SQL, 3 fixture-static, 6/6 real SQL).
- S0–S4 (2026-12-02): SQL-00 support-matrix ADR 0017; mandatory `IncludedSchemas`/`ExcludedObjects` applied in SQL
  with cross-boundary foreign-key warnings; deterministic `CatalogWarning`s and named diagnostics for skipped
  graph/memory-optimized/external/ledger metadata; the administrator `publicGuide` through overlay, merged catalog,
  canonical JSON/hash and `CatalogReadView`; `CatalogSnapshot`/`CqmBinder` binding from/join sources, fields, aliases
  and relationships; `CqmQueryLimits` for page/row/width/depth budgets. QA8-01 (serialized real-SQL tests), QA8-02
  (`Serialize(query, limits)`) and QA8-05 (boundary test now inspects internal members) are closed. Local gates:
  408 non-SQL, 3 fixture-static, 4/4 real SQL on `sql1`. Q1 (2026-12-02) returned PASS_WITH_MINORS; Q1-01
  (hidden names in persisted warnings) and Q1-02…06 were fixed in `a52b932`; the final local gate is 412 non-SQL. Focused Q1b verification on `9e92ca8` confirmed all six fixes
  (64 probe assertions, 4/4 real SQL); its two P3 documentation/test residuals are closed.
- SQL-01c catalog boundary test: public `Protocols`/`Web` surfaces may not expose `MergedCatalog` or
  `TechnicalCatalog`, so future adapters must resolve metadata through `CatalogReadView`.
- Owner-requested 2026-11-04 QA/architecture checkpoint (historical, in Git) of `2f63e58`: TS3 reproductions closed, 359 full local tests + 3 fixture-static pass, exact-source CI observed; ADR 0016's structural slice independently accepted. Added [SQL-00–17 delivery plan](./backlog.md), dependencies, per-step test gates and full handoff-v1 acceptance crosswalk; no application implementation or scope expansion. The QA report, plan and tracking were then fast-forwarded from `main-qa` to `main`; that documentation checkpoint is local until pushed.
- Independent post-fix QA (historical, in Git) of published `f16f653`: verifies exact-source green CI and original fixes, reproduces TS3-01/02/03, and is now followed by a local fix cycle that closes them with regressions. The report was merged from `main-qa` into `main`; the new fix commit is not pushed.
- Owner-requested 2026-11-02 adversarial QA (historical, in Git), saved locally on `main-qa` over unpublished CQM commit `dbe98fb`: fresh warning-free build, 324 passing non-SQL tests, package/link audits, independent Core and real-SQLite probes, explicit open catalog/CQM findings and pinned-SDK/SQL CI limitations. Updated restart/backlog/roadmap/CQM tracking without changing production code or publishing local development.
- Initial project setup.
- MCP connector concept for SQL DQL queries.
- Public project handoff documenting the transition from Qwen 3.6 35B to Codex 5.6 Terra.
- A verified project-status document and an initial recovery-first backlog.
- Imported the complete original `AI_DATA_GATEWAY_HANDOFF.md` as the authoritative product and architecture baseline, with an identical SHA-256 hash to the supplied source file.
- Added a milestone-based v1 roadmap with explicit outcomes and exit gates.
- Added the annotated historical tag `legacy-poc-final-2026-07-18` at the final committed PoC state.
- Added ADR 0001, recording `thesqlodatamcp` as the definitive product/repository name and closing repository/licensing decisions.
- Added ADR 0002, selecting `TheSqlODataMcp` for .NET projects, assemblies, and namespaces and `thesqlodatamcp.slnx` for the solution file.
- Added executable .NET 10 spikes for MCP Streamable HTTP and structured content, runtime OData EDM without EF, OpenIddict APIs, strict Markdown/YAML/JSON Schema validation, and disposable SQL Server testing.
- Added ADR 0003 for the accepted MCP, OData, OpenIddict, and catalog-library baseline.
- Added ADR 0004 for Testcontainers-based SQL Server integration testing; it is now accepted after the real owned-container path passed on GitHub Actions.
- Added a version-controlled technical-lead skill, root `AGENTS.md`, and development-state checkpoint so architecture, QA evidence, open gates, and next work survive conversational resets.
- Added the production `thesqlodatamcp.slnx` baseline with five source projects and four test projects, preserving the approved dependency directions and keeping research spikes outside the solution.
- Added central package management, shared .NET 10/C# 14 build policy, nullable analysis, warnings-as-errors, analyzers, formatting rules, deterministic compilation, and SDK pinning.
- Added safe handoff-shaped example configuration, local-secret ignore conventions, six deterministic scaffold tests, an offline Markdown link verifier, and a CI workflow for restore, build, tests, formatting, and documentation links.
- Added ADR 0005 recording the accepted solution, dependency, package-placement, build, configuration, and CI baseline.
- Added a versioned provider-neutral reporting-catalog contract with 8,128 deterministic rows across twelve tables, portable relationship/feature expectations, and explicit SQL Server extensions.
- Added SQL Server reset/bootstrap and teardown scripts covering multiple schemas, composite and ambiguous relationships, computed and temporal columns, broad type metadata, keyless views, descriptions, and programmable objects that future introspection must exclude.
- Extended the SQL Server spike with external-server and owned-Testcontainers modes, static contract/`GO` parser tests, metadata/data assertions, guaranteed fixed-database cleanup, and a dedicated Docker-capable CI job.
- Isolated spike package pins from production Central Package Management so every research spike remains independently restorable.
- Verified the first GitHub Actions run on the intended Ubuntu runner: production validation and the dependent disposable SQL Server integration job both passed, closing Milestone 0.
- Added the provider-neutral technical Catalog Core with stable physical identities, canonical/provider types, fields, keys, indexes, relationships, keyless views, temporal metadata, construction-time invariants, canonical JSON, and deterministic SHA-256 structural hashes.
- Added ADR 0006 recording the accepted technical-catalog representation and the boundaries left for later Milestone 1 slices.
- Added a deterministic SQL Server catalog type mapper with strict metadata validation, preserved provider details, conservative `unknown` behavior, and unit coverage across supported scalar and storage boundaries.
- Added ADR 0007 recording the accepted SQL Server type-mapping boundary and explicit-unknown policy.
- Added the first SQL Server introspection slice for user tables, views, columns, provider types, descriptions, identity/computed/temporal/rowversion flags, deterministic projection, and structural exclusions.
- Added a production integration test that runs the introspector twice against the deterministic SQL Server fixture and verifies catalog shape, exclusions, metadata, stable canonical JSON/hash, and teardown.
- Added ADR 0008, accepted after the production introspector and deterministic fixture passed on the Docker-capable GitHub Actions runner.
- Added SQL Server primary/alternate key, useful standalone index, and foreign-key introspection through one fixed read-only multi-result command.
- Added ordered projection and validation for composite keys, index key fields, self/multiple/composite relationships, and relationship target integrity.
- Extended the deterministic SQL Server fixture and production integration assertions with a standalone composite index, filtered-index behavior, constraint-backing index exclusion, and representative relational metadata.
- Added ADR 0009 for the relational-metadata discovery boundary, accepted after the production introspector's key, index, and foreign-key projection passed on the Docker-capable GitHub Actions runner.
- Added `MergedCatalog`, `MergedEntity`, `MergedField`, and `MergedRelationship` to `TheSqlODataMcp.Core`, produced by a new `CatalogMerger.Merge(TechnicalCatalog, SemanticOverlay?)`: physical entities annotated with overlay display metadata, an effective key (overlay `odata.key` override, else physical primary key, else keyless), and a discovered/configured relationship union, each entity's physical object always reachable and never lost.
- Added `MergedCatalogCanonicalJson` for deterministic canonical JSON and a structural SHA-256 hash of the merged view, sensitive to every overlay-attributable change.
- Added ADR 0011 for the merge-precedence boundary, accepted after GitHub Actions run 32064882285 passed both `validate` and `sqlserver-integration`.
- Added `CatalogRevision` and `CatalogRevisionFactory` to `TheSqlODataMcp.Core`: an immutable, timestamped, hash-addressed snapshot of one catalog build attempt (succeeded with a `MergedCatalog`, or failed with collected validation errors), and its first production consumer, which runs `CatalogMerger.Merge` and computes both existing canonical-JSON structural hashes. Deliberately defers multi-revision activation/rollback, SQLite persistence, and a separate capability type to later work. Confirmed by GitHub Actions run 32593045333 (both `validate` and `sqlserver-integration` passed). See ADR 0012.
- Added SQLite/EF Core control-store persistence for `CatalogRevision`: `StoredCatalogRevision`, `CatalogRevisionMapper.ToStored`, `CatalogRevisionStore` (`SaveAsync`/`GetAsync`) over a new `ControlStoreDbContext`, and the `InitialCreate` migration. New `TheSqlODataMcp.Persistence.Tests` project with a real temp-file SQLite fixture. Confirmed by GitHub Actions run 34054740259 (commit `fa60da4`). See ADR 0013.
- Added atomic catalog activation, last-valid rollback, and the four handoff bootstrap modes: `StoredCatalogRevision.ActivatedAt`/`Activate`, `CatalogRevisionStore.GetActiveAsync`/`ActivateAsync`, `CatalogBootstrapMode`/`CatalogBootstrapPolicy` (Core), and `CatalogBootstrapCoordinator` (Persistence) tying policy, revision building, and persistence into one startup decision. Confirmed by GitHub Actions run 34055825384 (commit `4e738dd`). See ADR 0014.
- Added catalog JSON→domain deserialization and an in-memory search index: `TechnicalCatalogCanonicalJson.Deserialize` and `MergedCatalogCanonicalJson.Deserialize` (inverses of their existing `Serialize` methods), `CatalogRevisionMapper.ToDomain` chaining both to rebuild a live `CatalogRevision` from a stored row, and `CatalogSearchIndex` (O(1) entity lookup plus a ranked `Search` across entity/field names, aliases, descriptions, warnings, and relationships) — closing the backlog's "in-memory catalog/search indexes" item. Confirmed by GitHub Actions run 34058927181 (commit `bb60830`). See ADR 0015.
- Added `CatalogPipelineIntegrationTests`, composing the full Milestone 1 pipeline against real infrastructure end to end for the first time: real SQL Server introspection feeds a real semantic overlay import, merge, and revision construction, persisted into a real file-backed SQLite control store through `CatalogBootstrapCoordinator`, deserialized back via `CatalogRevisionMapper.ToDomain`, and searched via `CatalogSearchIndex` — proving drift detection, lossless round-trip, and overlay-derived search all compose correctly against real infrastructure rather than only in isolated unit coverage. Confirmed by GitHub Actions run 34157200538 (commit `2dab42e`). Closes Milestone 1's last backlog item; Milestone 1 — Catalog foundation is now complete.
- Extended `CatalogPipelineIntegrationTests` to also prove, through the same real infrastructure: an overlay-configured (non-FK) relationship (`sales.Invoices` → `archive.Invoices`), non-ASCII overlay text surviving the real SQLite round trip, an overlay entry on the genuinely keyless `reporting.InvoiceDetail` view, and a failed-then-succeeded `CatalogBootstrapCoordinator.RunAsync` sequence against the real SQL-Server-introspected catalog. Closes the four coverage gaps the second independent QA pass had identified. Confirmed by GitHub Actions run 34400385178 (commit `223ac49`).
- Added the versioned CQM v1 contract in `TheSqlODataMcp.Core.Cqm`: immutable query/expression types, a published strict JSON Schema (`CqmSchema.Json`/`CqmJson.SchemaJson`), strict parse/serialize (`CqmJson`), and catalog-independent structural validation (`CqmValidator`) with stable `cqm.*` codes and JSON paths. Parsing also rejects duplicate JSON properties and unpaired UTF-16 surrogates, preserves valid huge `double`/`json` literals, and filters schema-evaluator branch noise from reported paths. The model cannot represent writes, raw SQL, or SQL fragments. See ADR 0016 and `docs/cqm.md`.

### Fixed
- Closed the 2026-11-09 QA7 findings on the CQM/overlay input boundary: literal `value` trees are no longer
  interpreted as query structure (SQL7-01); the configured JSON depth reaches every DOM/serializer parser (SQL7-02);
  the published schema and `docs/cqm.md` document the default widths/page limit (SQL7-03); and overlay diagnostic
  paths decode JSON Pointer segments without corrupting `/` or `~` in names (SQL7-04). Added the SQL-A5 child-process
  resource harness and SQL-A6a bounded error lists (`TotalErrors`/`Truncated`, 100 reported). Local gates: 379 non-SQL
  tests, formatter and links pass; remote CI pending.
- Closed the post-fix QA residuals: a null relationship join pair returns `overlay.schemaViolation` from both import
  entry points instead of `NullReferenceException` (TS3-01); `CatalogReadView` sanitizes the exposed physical FK graph
  and omits catalog-level narrative, so a default serializer cannot reach a hidden target (TS3-02); and temporal
  literals reject a present decimal separator with zero digits (TS3-03). Adapter wiring remains a Milestone 3/4 gate.
- Closed the local 2026-11-02 adversarial QA repairs on top of the CQM contract: semantic-overlay-only changes are
  detected by `ImportIfChanged` (TS-03); malformed YAML subgraphs, non-finite numbers and schema-evaluator overflow
  return stable errors and YAML/Markdown size/depth/nodes are bounded (TS-04); activation timestamps are monotonic and
  active selection no longer materializes historical JSON (TS-07); CQM joins can represent automatic relationship
  resolution (TS2-01); temporal literals use a complete deterministic grammar (TS2-02); and `CatalogReadView` provides
  the exposed-only core boundary for future adapters (TS-01). Local gates with pinned SDK 10.0.110: 349 non-SQL tests,
  2 real SQL Server integration tests, formatter and Markdown-link checks pass. TS-02/TS-06 remain explicit hosting/auth
  gates; TS-05/08/09/10 remain triaged design/automation debt. No push was performed.
- Bumped `Microsoft.Data.SqlClient` from 6.1.1 to 6.1.8 (centrally and in the independently pinned SQL Server spike) after the 2026-10-13 advisories [GHSA-846f-f764-76mx](https://github.com/advisories/GHSA-846f-f764-76mx) and [GHSA-2fmv-rv2c-59x7](https://github.com/advisories/GHSA-2fmv-rv2c-59x7) made the previous version's transitive `System.Security.Cryptography.Pkcs` 9.0.4 fail `dotnet restore` with `NU1902`/`NU1903`. Version 6.1.8 pulls the patched `System.Security.Cryptography.Pkcs` 9.0.21. Restore with audit enabled, warning-free build, all 257 non-SQL test cases, and the spike's static tests pass locally; GitHub Actions run [40712860264](https://github.com/tonyexpo/thesqlodatamcp/actions/runs/40712860264) passed both `validate` and `sqlserver-integration` on commit `6650f68`, including the real SQL Server integration gate, accepting the upgrade. See ADR 0004's and ADR 0005's subsequent-evidence notes.
- Fixed `CatalogMerger` silently accepting a semantic overlay's `odata.key` list containing a duplicate field name (e.g. `key: [Id, Id]`), which produced a malformed `MergedEntity.EffectiveKeyFields` composite key with a repeated field instead of failing; found during an independent post-acceptance QA audit of ADRs 0006–0011. Added `CatalogMergeErrorCodes.ODataKeyFieldDuplicate`, a merge-time duplicate check that fires independently alongside the existing not-found check, and `minLength`/`uniqueItems` on the embedded JSON Schema's `odata.key` definition as defense-in-depth for the YAML-import path. Confirmed by GitHub Actions run 32591453356 (both `validate` and `sqlserver-integration` passed). See ADR 0011's subsequent-evidence note.
- Bumped `Testcontainers.MsSql` from 4.8.1 to 4.14.0 (centrally and in the independently pinned SQL Server test spike) after the previous version's transitive `SSH.NET` 2024.2.0 dependency triggered a CI-blocking `NU1903` high-severity advisory during `dotnet restore`. Updated `SqlServerReportingCatalogFixture.cs` and the spike's `MsSqlContainerTests.cs` for `MsSqlBuilder`'s new non-obsolete constructor, which now requires the image explicitly rather than defaulting one. Confirmed by GitHub Actions run 32059087651 (both `validate` and `sqlserver-integration` passed); see ADR 0004's subsequent-evidence note.
- Fixed `CatalogMerger` throwing an unhandled exception instead of returning a `CatalogMergeResult` failure when overlay content contained whitespace-only entity display names/names or a whitespace-only relationship YAML key; the latter now has its own error code, `merge.relationshipNameInvalid`.
- Fixed a thread-safety defect in `SemanticOverlayImporter` (ADR 0010): its shared static `JsonSchema` instance was not safe to evaluate concurrently, measured at roughly 42% silent validation-bypass under concurrent load; fixed by serializing schema evaluation. See ADR 0010's subsequent-evidence note.

### Changed
- Started Milestone 2: the CQM v1 contract, schema, strict JSON entry point, and structural validator are implemented; catalog resolution, type inference, normalization, join resolution, and SQL compilation/execution remain pending.
- Aligned README, roadmap, architecture, development-state, and changelog with the completed Milestone 1 (ADR 0006–0015, including the fifth test project) and the 2026-10-28 dependency baseline. No product scope changed.
- Normalized SQL Server's fixed-width `sys.objects.type` catalog value at the query boundary so user tables and views reach strict projection as deterministic `U`/`V` values.
- Verified the table/view/column introspection foundation end to end in GitHub Actions, including deterministic repeat discovery, metadata/exclusion assertions, and fixture teardown.
- Corrected the interpretation of v0.6.0: the project compiles, but MCP tool discovery and end-to-end interoperability were not verified. The current `McpTools` class is not marked with the SDK-required `McpToolType` attribute.
- Reclassified the current implementation as an incomplete proof of concept, not a deployable read-only SQL connector.
- Reworked README, architecture, backlog, and project status around the authoritative AI Data Gateway baseline.
- Replaced the earlier incremental MCP → OData → “ATP JSON” assumption with the settled architecture: MCP Streamable HTTP, OData 4.01, JSON/HTTP `QUERY`, and one shared Canonical Query Model.
- Confirmed Apache License 2.0 and retention of this existing public repository for the clean implementation.
- Replaced the “AI Data Gateway” working title in current project documentation with the definitive public name `thesqlodatamcp`; the original imported handoff remains unchanged.
- Moved the recurring SQL Server CI gate from the real API spike path to the production introspector path while retaining the spike's static fixture checks.
- Replaced the introspector's empty key/index/relationship projection with complete physical relational metadata while preserving the single fixed-command and provider-neutral boundaries.
- Verified the complete SQL Server introspection foundation (tables, views, columns, keys, indexes, foreign keys) end to end in GitHub Actions on the real deterministic fixture, closing the Milestone 1 introspection backlog item.
- Added semantic overlay Markdown/YAML front-matter import and strict validation (`SemanticOverlay`, `SemanticOverlayImporter`) to `TheSqlODataMcp.Core`: dual-stage strict-YAML-deserialization plus versioned-JSON-Schema validation, rejection of the six forbidden top-level sections, physical-reference validation against a discovered `TechnicalCatalog`, and a collected-errors result type instead of throw-per-violation. Import/validation only; overlay merge into the technical catalog is a later slice.
- Added ADR 0010 for the semantic overlay import/validation boundary, accepted after GitHub Actions run 32059087651 passed both `validate` and `sqlserver-integration`.
- Updated `AGENTS.md`, the `thesqlodatamcp-technical-lead` skill, and `docs/development-state.md`'s operating model to a conditional implementation-assignment policy: Claude Code sessions running with Ultracode's Dynamic Workflow now own development, independent QA, architecture, and documentation directly, dynamically choosing per task whether to implement directly (with mandatory independent sub-agent review before acceptance) or assign a dynamically chosen sub-agent; Codex, and Claude Code without Ultracode, keep the original static assignment to a fixed dev-senior sub-agent.

### Removed
- Removed the obsolete legacy C# project, static settings, unit-test project, and accidentally tracked `bin/`/`obj/` artifacts from `main`. They remain recoverable from `legacy-poc-final-2026-07-18` and Git history.
- Removed the obsolete PoC agent-handoff and QA documents from `main` to keep the active documentation focused on the clean implementation. Their history remains available in Git.

### Known limitations
- The host is runnable and exposes anonymous liveness/readiness only; there is no data surface, no OAuth and no quick start for a complete deployment yet.
- Milestone 1 (catalog foundation) is complete: introspection, semantic overlay import/validation, merge, revision lifecycle, SQLite persistence, atomic activation/rollback/bootstrap modes, JSON deserialization, and the in-memory search index are all implemented and accepted with real CI evidence, including one end-to-end test composing the full pipeline against real SQL Server and a real SQLite control store.
- The CQM v1 contract is executable at library level: binding, type inference, normalization, planning, one-SELECT compilation, execution and the compact envelope are implemented and tested; no protocol adapter exposes them yet.
- The ASP.NET Core host runs the startup lifecycle (SQLite migration, catalog bootstrap/activation, readiness); request-time catalog/query endpoints arrive with SQL-08 and authentication with SQL-09/10.
- JSON, OData, MCP, OAuth, administration, packaging, and end-to-end product paths remain pending milestones.

## [v0.6.0 - MCP Server Hosting Attempt]

### MCP Server & Tools Integration
- Added a compiling attempt to wire up the ModelContextProtocol server transport and tool registration in `Program.cs`.
- Used Microsoft.Extensions.Hosting's generic host pattern (`Host.CreateApplicationBuilder`) to initialize the application.
- Applied `[McpToolAttribute]` to three methods and used `AddMcpServer`, `WithStdioServerTransport`, and `WithToolsFromAssembly`.
- The project compiles successfully with zero errors, but the class-level `[McpToolType]` marker and a protocol-level verification were omitted; this version must not be described as completed MCP tool registration.

## [v0.5.1 - Phase 5 Structure & Authentication (Transport/Tools Placeholder)]

### MCP Server & Authentication
- Completed Phase 5 structure: Bearer token authentication validation implemented using the token from `settings.json`.
- MCP server initialization structure prepared using `ModelContextProtocol.Server`.
- Note: Transport initialization (stdio) and tool registration execution are left as placeholders pending full SDK API alignment or a compatible version of the `ModelContextProtocol` package, as the current version (0.1.0-preview.1.25171.12) does not expose `ModelContextProtocol.Protocol.Models` or `ModelContextProtocol.Transport.Stdio`.

## [v0.5.0 - Phase 3, 4 & 5 Completion: SqlClient Connector, MCP Tools Execution & Server Initialization Structure]

### Database Connector & MCP Tools
- Completed Phase 3: Implemented `DatabaseConnector` with `ListTables()` and `GetTableSchema(tableName)` using `SqlConnection` and `SqlCommand`.
- Completed Phase 4: Implemented `McpTools.ExecuteDqlQueryAsync` to execute validated DQL queries via `SqlClient` with parameterized conditions.
- JSON condition processing is now supported in `execute_dql_query`, converting JSON filters to parameterized SQL WHERE clauses.
- Security enforcement ensures all values are passed as pure parameters via `SqlCommand.Parameters`.

## [v0.2.0 - Architectural Decisions & v1 Scope]

### Platform & Stack
- Target framework updated to .NET 10 (`net10.0`).
- Database access restricted to direct ADO.NET `SqlClient` for MS SQL Server (no EF/ORM).
- MCP integration via the `modelcontextprotocol` NuGet package.

### Security & Auth
- Implemented strict DQL-only enforcement to prevent SQL injection and data modification (Option A: T-SQL DQL Parser & Validator).
- Authentication simplified to simple Bearer token authentication with a direct token saved locally in a settings file for v1.

### MCP Tools (v1)
- Exposed tools: `list_tables`, `get_table_schema(table_name)`, `execute_dql_query(table_name, where_conditions_json_or_sql)`.
