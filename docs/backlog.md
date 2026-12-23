# Backlog — thesqlodatamcp

Owner-agreed plan to the handoff's complete **v1**. The product baseline and the v1 definition of done (§29) are in
[AI_DATA_GATEWAY_HANDOFF.md](AI_DATA_GATEWAY_HANDOFF.md); decisions in [decisions.md](decisions.md); current state in
[status.md](status.md). This plan elaborates the handoff, it never reduces it: deferring a v1 requirement needs an
explicit owner scope change.

## v1 endpoint and exclusions

Downloadable Windows/Linux and Docker application; SQL Server reporting source with read-only rights; persistent
SQLite control store; optional semantic import; real MCP OAuth client; entity and analytical queries; equivalent base
OData; CQM `QUERY`/`POST`; administrative revocation; restart without state loss.

**Not in v1:** report builder, raw SQL, query-result persistence/cache, per-user row/column security, other database
providers, scale-out, OData `$apply`/writes/navigation, cloud deployment. TS-08 (ordinal in the structural hash) and
TS-09 (dotted schema names) stay triaged debt unless a real database needs them.

## Step states

`PLANNED` → `IN_PROGRESS` → `IMPLEMENTED_PENDING_QA` → `DONE` (or `DONE — UAT pending`). Also `BLOCKED` (with reason),
`DEFERRED_BY_OWNER`. Effort S/M/L is relative, not a calendar promise.

## Milestone 2 — CQM and SQL Server query engine (done)

Milestones 0 (rebaseline) and 1 (catalog foundation) are done; see *Done* below.

### SQL-00 — v1 support matrix · `DONE` (ADR 0017)
Approved by the owner on 2026-11-30 with the recommended defaults; record them as one ADR ("v1 support matrix")
in M2 preparation (S0).
1. Supported SQL Server versions for the source: *2019, 2022, 2025; the local `sql1` instance is the test target, its version is recorded in S0.*
2. Operating systems/artifacts: *Windows x64 and Linux x64 self-contained + Docker image.*
3. MCP clients proven end to end: *MCP Inspector plus one real desktop client chosen by the owner.*
4. Default exposure: *"visible unless excluded", but a non-empty `DataSource:IncludedSchemas` is required at startup
   (no implicit `dbo`).* Unblocks SQL-01a.
5. Public guide: *an administrator-written `publicGuide` overlay field is what `get_reporting_guide` returns; the catalog
   narrative stays internal.* Unblocks SQL-01d.

### Checkpoint B — discovery and exposure

| Step | Depends on | Deliverable and acceptance | Effort |
| --- | --- | --- | --- |
| **SQL-01a** | SQL-00 item 4 | `IncludedSchemas`/`ExcludedObjects` applied **in the SQL** (parameterized) by the introspector; FKs whose target is outside the boundary are dropped with a revision warning; options validated at startup. Accept: on the fixture with a second schema and a cross-schema FK, excluded objects are absent from the technical catalog JSON, control store and logs; the cross-schema FK yields a warning; empty `IncludedSchemas` fails validation naming the key. Closes TS-02. | M |
| **SQL-01b** | — | Introspection diagnostics: every projection/type-mapper failure names `schema.object[.column]`; unknown structural metadata (ledger `generated_always_type` 5–8, graph, in-memory, external tables) is skipped with a named warning; inconsistent metadata fails with a named error. Needs a warnings representation on the technical catalog. Accept: ledger column and graph table → catalog built + warnings; corrupt decimal metadata → one error naming the column. Closes TS-05. | M |
| **SQL-01d** | SQL-00 item 5 | `publicGuide` overlay field and `CatalogReadView.PublicGuide`: schema, importer, canonical JSON, hash. The guide states that the server verdict is authoritative over schema-only client validation (TS5-03). Accept: round-trip, hash changes with the field, absent field → `null`; hidden-object names in the guide are the administrator's responsibility (documented). | S |

Checkpoint B acceptance: discovery/exposure probes on the real SQL fixture in CI; no hidden object name in any serializer.

### Checkpoint C — bound identifiers

| Step | Depends on | Deliverable and acceptance | Effort |
| --- | --- | --- | --- |
| **SQL-02a** | Checkpoint B | `ICatalogSnapshot` (immutable `CatalogReadView` + revision id) and `CqmBinder` for `from`, join sources, field references and aliases; unknown/hidden/ambiguous names fail with stable paths. | M |
| **SQL-02b** | 02a | Projection output columns, duplicate/ambiguous alias rules, `orderBy`/`having` alias resolution. | M |
| **SQL-02c** | 02a | One query, one revision: the binder captures the snapshot once; a test activates a new revision between bind and use and proves the old snapshot is used. | S |
| **SQL-02d** | 02a | `page.limit`/`offset` and query limits validated against a `Query:*` options type, reusing `CqmLimits` (absorbs SQL-A6b). | S |

Checkpoint C acceptance: table-driven tests for hidden, unknown, case-different and duplicate names; no source
identifier ever built from request text. **No host code (SQL-07+) starts before checkpoint C.**

### Query engine

| Step | Depends on | Deliverable and acceptance | Effort |
| --- | --- | --- | --- |
| **SQL-03** | SQL-02 | Deterministic expression normalization, operand/result typing, nullability, literal conversions, operator/function/aggregate capabilities, provider-independent errors. Accept: complete vocabulary tables, null semantics, numeric/temporal precision, overflow, division, malformed/deep/large trees; normalization idempotent. | L |
| **SQL-04** | SQL-03 | Joins: explicit `on` > named relationship > automatic only if one unambiguous candidate; inner/left, composite equality, prior-source linkage; reject cross/disconnected/cyclic shapes. Entity vs analytical classification, grouping, aggregates, `having`. Accept: ambiguity errors list candidates; self/composite joins, keyless sources, aggregate nulls, join amplification. | L |
| **SQL-05** | SQL-04 | SQL Server compiler and typed parameter binder: one `SELECT`, bracket-quoted catalog identifiers, deterministic aliases, explicit SQL types for every parameter, no SQL fragments or EF reporting model; total count as a separate controlled operation. Accept: golden tests for the v1 vocabulary; adversarial strings cannot add SQL/batches/comments/writes; compiled examples run on the real fixture with typed expected results. | L |
| **SQL-06** | SQL-05 | Execution: read-only ADO.NET connection, typed reading, cancellation/timeout/concurrency, row/page/byte/join/group/depth/node budgets, `MaxResultBytes` enforced while reading, permit released in `finally`; compact result envelope (§10). Accept: real SQL tests at/below/above limits, cancelled/slow/source-down queries, no literal/data leakage in logs; docs state pagination does not bound scan cost. | L |

## Milestone 3 — Host and JSON API

| Step | Depends on | Deliverable and acceptance | Effort |
| --- | --- | --- | --- |
| **SQL-07** | SQL-01, SQL-06 | ASP.NET host lifecycle, SQLite migrations, bootstrap/introspection/validation/activation/readiness order (§16), fail-safe configuration and secrets. TS-06: forwarded-header allow-list, PublicBaseUrl/TLS validation, empty bootstrap token = admin disabled, MCP `Origin` policy, each with a startup test. Accept: empty/new/old SQLite, restart, invalid bootstrap, clock rollback, source outage/recovery; live ≠ ready; spoofed forwarding cannot alter auth/issuer. No anonymous data exposure. | L |
| **SQL-08** | SQL-06, SQL-07 | JSON/HTTP vertical slice (§12): catalog/entity routes, `QUERY` and `POST` on one handler, `/query/validate` without execution, vendor media type, `Accept-Query`, Problem Details. Deny by default until SQL-09/10. Accept: negotiation/method/body/unknown-property errors, hidden metadata denial, real HTTP tests on the host. **State: DONE (ADR 0022, Q4c PASS_WITH_MINORS on `83b12f4`); the surface is authenticated by SQL-10 OAuth.** | M |

## Milestone 4 — OAuth and backoffice

| Step | Depends on | Deliverable and acceptance | Effort |
| --- | --- | --- | --- |
| **SQL-09** | SQL-07 | Persist OpenIddict state, crypto/data-protection keys and hashed one-time approval tokens; control store holds no query results. Accept: restart keeps state without plaintext secrets; backup/restore with key material rehearsed. **State: DONE (ADR 0023, QA checkpoint 1 PASS_WITH_MINORS on `f3a396c`).** | M |
| **SQL-10** | SQL-09 | Standalone OAuth: discovery/protected-resource metadata, capped/rate-limited public DCR, authorization code + PKCE, resource indicators, reference tokens, refresh, client/admin revocation. Accept: a real client authorizes; wrong PKCE/resource/redirect, replay, expiry and registration abuse fail; revocation effective on the next request and after restart; anonymous access denied. **State: DONE — UAT pending (ADR 0024, QA checkpoint 1 PASS_WITH_MINORS on `f3a396c`).** | L |
| **SQL-11** | SQL-01, 07, 09, 10 | Protected minimal backoffice (§15): separate admin login, secure short sessions, CSRF/same-site/brute-force defenses; status/source test, approval tokens, OAuth revocation, catalog upload/validate/activate/recover/refresh/export, sanitized audit. Accept: browser tests for unauthorized/CSRF/expired sessions, invalid uploads, last-valid recovery, revoke → immediate denial. No raw SQL box or raw token listing. **State: DONE — UAT pending (ADR 0025, QA checkpoint 2 PASS_WITH_MINORS on `b3d191f`). "Browser tests" are implemented as HTTP-level host tests (TestServer); the real-browser check is in the Milestone 4 UAT.** | L |

## Milestone 5 — OData and MCP adapters

| Step | Depends on | Deliverable and acceptance | Effort |
| --- | --- | --- | --- |
| **SQL-12** `DONE — UAT pending` | SQL-04, 06, 08, 10 | OData v1: runtime EDM, service document/CSDL, tables and keyed views, key/collection routes, select/filter/orderby/top/skip/count, server paging; published capability matrix; unsupported features fail explicitly. Accept: real OData client results match JSON CQM; hidden objects absent; Power BI tested where practical. | L |
| **SQL-13** `DONE — UAT pending` | SQL-06, 08, 10 | MCP Streamable HTTP: `get_reporting_guide`, `search_catalog`, `describe_entities`, `get_query_capabilities`, `query_data`, `aggregate_data`, `validate_query`; strict schemas and structured content; Markdown returned inertly. Accept: initialize/list/call/errors, auth/Origin denial, reconnect/restart, real OAuth MCP client + Inspector. | L |
| **SQL-14** `DONE` | SQL-08, 10, 12, 13 | Cross-adapter equivalence corpus (JSON POST/QUERY, MCP, OData) and least-privilege proof with a database account that cannot write. | M |

## Milestone 6 — Hardening and v1 release

| Step | Depends on | Deliverable and acceptance | Effort |
| --- | --- | --- | --- |
| **SQL-15** `DONE — UAT pending` | SQL-11, 14 | Threat model (§20), supply chain/secrets/errors review, bounded concurrent load, SQLite/crypto recovery, disk-full/permission/restart tests; triage TS-05/08/09/10 on evidence. Logs exclude tokens/literals/results/Markdown. | L |
| **SQL-16** `DONE — UAT pending` | SQL-15 | Docker/Compose and self-contained Windows/Linux artifacts, sample DB/catalog/config, install/OAuth/catalog-authoring/backup/restore/upgrade/troubleshooting guides. Accept: clean installs and upgrades from real artifacts; restore to another host. | L |
| **SQL-17** `DONE — UAT pending` | SQL-16 + all | RC: frozen artifact, complete suites, client/security matrix, capability docs, release notes, final adversarial review. Accept: every §29 row evidenced (table below); owner authorizes tag and release. | M |

### Handoff §29 acceptance crosswalk

SQL-17 closed it with the evidence recorded in [release-candidate.md](release-candidate.md): rows marked PARTIAL are evidenced as far as the development environment allows and name the owner check that remains (listed under UAT).

| User outcome | Steps | Required proof | State (SQL-17) |
| --- | --- | --- | --- |
| Download release/container | SQL-16/17 | Install the frozen published artifact | PARTIAL (build and run the image and Compose; Windows) |
| Configure SQL Server + persistent SQLite | SQL-01/07/16 | New host, persisted volume, no source writes | PARTIAL (second host, own SQL Server login) |
| Import optional Markdown/YAML | SQL-01/07/11 | Both input shapes and the no-overlay case | EVIDENCED |
| Start the app | SQL-07/16 | Readiness/liveness and failed-source behaviour | EVIDENCED |
| Authorize a real MCP client via OAuth | SQL-09/10/13 | Real client flow, not a mock token | PARTIAL (real MCP clients, HTTPS) |
| Discover/inspect the catalog | SQL-01/08/12/13 | Hidden-object denial; type/key/relationship metadata | EVIDENCED |
| Entity and analytical queries without SQL | SQL-02–06/13 | Real fixture golden outputs and injection negatives | EVIDENCED |
| Equivalent base OData | SQL-12/14 | Client plus shared equivalence corpus | PARTIAL (Excel, Power BI) |
| JSON `QUERY` or `POST` | SQL-08/14 | Both methods, same handler/result | EVIDENCED |
| Revoke a client in the backoffice | SQL-10/11/14 | Immediate denial, persistent revocation | PARTIAL (real browser) |
| Restart without losing OAuth/catalog | SQL-07/09/10/16 | SQLite/keys restored, valid and revoked states | PARTIAL (Docker volume, second host, version upgrade) |
| Source cannot write; docs accurate | SQL-14–17 | Least-privilege proof, reviewed docs | PARTIAL (production login, first-timer read) |
| Unsupported OData explicit; real clients | SQL-12–17 | Capability matrix and interoperability logs | PARTIAL (real OData client logs) |
| Windows/Linux downloads work | SQL-16/17 | Clean-machine artifact smoke per OS | PARTIAL (Windows run, second Linux distribution) |

## Post-v1

Direction from the handoff: v2 richer relationships/OData navigation, explain, external OIDC, SQL Server control store,
multi-replica foundations; v3 OData analytics, Entra ID, managed identity, keyset paging, Power BI hardening; v4
PostgreSQL/MySQL and read-only GraphQL preview; v5 ODBC dialects incl. Databricks/Spark SQL; v6 mature OData 4.01
profile and stable extension contracts. Not pulled into v1 without an owner scope change.

## UAT — Milestone 2

None pending (Milestone 2 has no owner-only checks).

## UAT — Milestone 3

None pending on its own; the HTTP surface is accepted together with the Milestone 4 OAuth flow below.

## UAT — Milestone 4 (owner)

- Run the gateway with `Hosting:PublicBaseUrl` over HTTPS and a real SQL Server, and authorize a real OAuth client
  (for example a desktop MCP client or a browser OAuth client): approval token → consent page → code + PKCE → token →
  `GET /api/v1/catalog` and a `POST /api/v1/query` with the token. Revoke the client and see the next request denied.
- Open `/admin` in a real browser (the suite is HTTP-level only): sign-in with the admin token, session cookie
  (`SameSite=Strict`, `HttpOnly`, `Path=/admin`), forms render under the CSP (no scripts, one inline style hash),
  the multipart overlay upload works, the session ends after 30 minutes, logout and a second tab behave.
- In the backoffice: create an approval token (shown once), revoke it and see its sessions denied; upload an invalid
  overlay and see the last valid catalog keep serving; activate a valid one; roll back; refresh the source; stop the
  source and read the readiness reason; export the merged catalog; prune revisions; read the audit page.
- Restart the gateway and confirm the uploaded overlay, the catalog revision and the OAuth clients survive; confirm
  the control-store file and key file are not world-readable on the real host. Rehearse backup/restore of the
  SQLite file together with the master key.

## UAT — Milestone 5 (owner)

- Choose the second desktop MCP client required by ADR 0017 item 3 (blocks SQL-13 acceptance only), connect it to
  `/mcp` through the OAuth flow and run `search_catalog`, `describe_entities` and a `query_data` call.
- Connect the MCP Inspector to `/mcp` (initialize, list tools, call each tool, an invalid-argument call, a denied Origin).
- Read `/odata` with a real OData client (Excel Power Query or Power BI Desktop): service document, `$metadata`, a
  collection with `$select/$filter/$orderby/$top`, paging through `@odata.nextLink`, and `$count`; compare the numbers with
  the JSON API for the same data. Confirm hidden entities never appear in any client.
- With the real OAuth flow over HTTPS, authorize one OData client and one MCP client and confirm each works with its own
  resource. The audience is the gateway as a whole (ADR 0024): a token for `/mcp` is accepted by `/odata` by design, and a
  token naming a foreign resource is refused.
- Confirm the SQL Server login used in production is `db_datareader` only (SQL-14 proves the gateway works and cannot
  write with such a login; provisioning it is the operator's step).

## UAT — Milestone 6 (owner)

SQL-15 (hardening; SQL-16/17 add their own items):

- Restore rehearsal on a second host: copy the SQLite file with its `-wal`/`-shm` and `<db>.keys`, confirm OAuth clients,
  grants, revocations and the signing keys survive; then repeat without the key file and confirm `/health/ready` reports
  `security-key-mismatch` and the gateway never creates new keys; put the key file back and confirm recovery without a restart.
- Read-only and full-volume rehearsal on a real volume (the sandbox runs as root and cannot simulate them): make the control
  store directory read-only, and fill a small volume. Expect `/health/ready` to flip for read-only, a generic `503` with
  `Retry-After` for writes on a full disk, liveness always up, and recovery when the condition is lifted.
- Start a second instance on the same control store and confirm it is refused (`control-store-in-use`), then stop the first and
  confirm the second becomes ready by itself.
- Run the gateway with `Logging:Console:LogLevel:Default=Debug` and real OAuth/OData/MCP traffic and read the console and the
  container log: no token, authorization code, approval or admin secret, filter literal, returned row, Markdown text or SQL
  text may appear.
- Run `eng/verify-supply-chain.sh` on your build host (it needs nuget.org) and review any deprecated-package notes.

SQL-16 (packaging; no Docker daemon and no Windows host were available to the development chat):

- Docker: `cd deploy && cp .env.example .env`, fill it in, `docker compose up -d --build`; the gateway must report healthy and
  `/health/ready` `200`. Then `docker compose --profile sample up -d --build` with the `SAMPLE_*` passwords and the sample
  connection string from the install guide; run the guide's first-start checks. Confirm the container runs read-only and
  non-root, and the named volume keeps state across `docker compose down` / `up`. Pin the base images by digest for the release.
- Windows: extract the `win-x64` archive on a clean Windows Server, set the settings from the install guide, run
  `thesqlodatamcp.cmd`, then register it with your service wrapper (`install-service-example.ps1` documents NSSM); run the
  first-start checks and a restart.
- Linux archive on a clean distribution (the sandbox has OpenSSL and ICU): install the unit file, `systemctl enable --now`,
  first-start checks; read-only data directory rehearsal (see above).
- A version-to-version upgrade: install a previous archive, create clients and a catalog revision, extract the new one over the
  same data directory, confirm state survives (the smoke only extracts the same version twice).
- Restore on a real second host (also with Docker volume copy as in the backup guide), with and without the key file.
- Read the guides as a first-time operator and report every step that did not work as written.
- Review `THIRD-PARTY-NOTICES.md` with your legal advisor, in particular the Microsoft.Identity.Client.NativeInterop licence
  (its terms limit redistribution), and decide whether the package can ship (it arrives through Microsoft.Data.SqlClient).

SQL-17 (release candidate; the evidence per §29 row and the owner remainders are in [release-candidate.md](release-candidate.md)):

- Decide the tag and the release of `v1.0.0-rc.1`; if you tag a merge commit, rebuild with `eng/publish-artifacts.sh` there and record the
  new hashes (the build embeds the source revision).
- Run the client matrix items listed in [client-security-matrix.md](client-security-matrix.md): a real desktop MCP client, MCP
  Inspector, Excel Power Query, Power BI Desktop, `/admin` in a real browser, the documented curl commands and `QUERY` through your proxy.

## Done

| Item | Outcome |
| --- | --- |
| Milestone 0 | Rebaseline from the handoff, naming/licence (ADR 0001), library spikes, solution scaffold, CI (2026-07-21). |
| Milestone 1 | Technical catalog, SQL Server type mapping and introspection, semantic overlay import/merge, revisions, SQLite persistence, activation/bootstrap, search (ADR 0006–0015, 2026-09-09). |
| QA repair gates 2026-11-02 | TS-03/04/07, TS2-01/02, TS3-01/02/03 fixed; `CatalogReadView` boundary. |
| CQM v1 structural slice | Strict DTOs, published JSON Schema, structural validator (ADR 0016, accepted 2026-11-04). |
| Phase A / A′ | SQL-A1–A4 input boundaries (request guard, linear expression validation, per-thread schemas, overlay crash safety); SQL7-01…04 fixes; SQL-A5 child-process probes; SQL-A6a bounded error lists. |
| SQL-01c | Public catalog boundary test (`CatalogBoundaryTests`). |
| QA0 2026-11-30 | Phase A′ + SQL-01c independently reviewed on `d51c117`: PASS_WITH_MINORS, no P0/P1; 380 non-SQL, 3 fixture-static, 2/2 real SQL serialized. |
| S0–S4 2026-12-02 | SQL-00 support-matrix ADR; SQL-01a/01b exposure filters and diagnostics; SQL-01d public guide; SQL-02a–02d snapshot binding and limits. Local gates: 412 non-SQL, 3 fixture-static, 4/4 real SQL; QA8-01/02/05 and Q1-01…06 closed. Q1 verdict PASS_WITH_MINORS. |
| S5–S8 2026-12-02 | SQL-03 normalization/typing/capabilities; SQL-04 analytical shape and explicit joins; SQL-05 parameterized SQL compiler; SQL-06 execution, limits and compact envelope. Local gates: 433 non-SQL, 3 fixture-static, 6/6 real SQL; Q2 FAIL, Q2b FAIL, Q2c PASS_WITH_MINORS on `352f0e5`. |
| Milestone 6 / SQL-17 2026-12-22 | Release candidate `1.0.0-rc.1`: capability reference, release notes, client and security matrix, §29 crosswalk with evidence per row ([release-candidate.md](release-candidate.md)); audience enforcement pinned at the protected endpoints, remaining OData refusals, YAML + Markdown bootstrap and hostile literals on real SQL tested. Gates on a clean clone: 1,055 non-SQL, 3 fixture-static, 25/25 real SQL, smoke 115 checks, archives reproducible. QA two rounds, no P0/P1. Merged as PR #13 (`fb26c1f`, 2026-12-23); tag and release are the owner's decision. |
| Post-RC QA fixes 2026-12-23 (PR #21) | Independent post-RC QA on `fb26c1f` found WC-01 (P1) and WC-02/03/04 (P2), fixed in `366e203`/`2a52fc2` with Core, host and real-SQL regression tests: unknown-typed columns rejected with `cqm.typeUnknown` before any read; OData empty/blank/plus-only query options fail explicitly; config limits bounded to the published CQM/JSON caps; IDN redirect URIs and `PublicBaseUrl` refused with ASCII-only consent/challenge authorities and non-ASCII authorize requests rejected directly. Fix-candidate QA on `366e203` was PASS_WITH_MINORS (no P0/P1; QA-R1-01 plus-only option and QA-R1-02 test coverage fixed in `2a52fc2`); final delta QA on `963a6e2` was PASS_WITH_MINORS (no P0/P1; QA-R2-01…05 P3 fixed in the final commit). WC-05 docs/guide realignment (archive links, stale pages, config/sample/ADR details) is included; WC-06…WC-12 remain deferred in `Carried over`. Merged into `main` as `8012cfc` (2026-12-23); Dependabot #16 merged as `f18f8e9` + follow-up `d37c1b8` with baseline/notices updates and OData 8.x warning suppressions. Gates on `d37c1b8`: build 0 warnings, 1,092 non-SQL, real SQL 26/26 (local SQL Server 2025), fixture-static 3, format/links/supply-chain/notices clean. UAT deferred to the end of development (D-04). |
| Milestone 6 / SQL-16 2026-12-22 | Packaging: deterministic self-contained Linux/Windows archives, Dockerfile and Compose (sample profile), sample database/overlay/config under the least-privilege login, operator guides, generated third-party notices, strict configuration (Q3-07) with exit code 78 and no stack trace (Q3-13), quiet first start, 413 for undeclared-length MCP bodies (Q4c-06 on real Kestrel). Local gates on `ce7e067`: 1,044 non-SQL, 3 fixture-static, 24/24 real SQL, Linux artifact smoke with 114 checks. Docker, Windows and a version-to-version upgrade are UAT. |
| Milestone 6 / SQL-15 2026-12-22 | Hardening: threat model and recovery tables (`docs/security.md`, ADR 0028), fail-closed key state and newer-database refusal, single-instance lock, live readiness probe, one error surface, bounded admission with deadline and byte budget on every column, schema-drift code, log floor against provider-scoped overrides, header-only bearer tokens, YAML alias refusal, OAuth/admin hardening, NuGet audit and Dependabot. Closes TS-05/10, OD-SEC-01, T2-06, T2-10, Q2c-03, QA8-04, REC-09 and the M4 AUTH-2/AUTH-R2-01/AUTH-R3-01, SanitizeName, key-file and migration-lock items. Local gates on `8cfccdb`: 1,020 non-SQL, 3 fixture-static, 23/23 real SQL; QA round 1 `9a86868` and round 2 `5395602` PASS_WITH_MINORS (no P0/P1). |
| Milestone 5 2026-12-22 | SQL-12 OData v1 adapter (ADR 0026, `docs/odata.md`), SQL-13 MCP Streamable HTTP adapter (ADR 0027), SQL-14 cross-adapter equivalence corpus and least-privilege proof. TS-01 wiring, Q3-06 and Q4c-12 closed. Local gates on `a5afc5c`: 909 non-SQL, 3 fixture-static, 18/18 real SQL; QA round 1 `ea33f0c` CHANGES_REQUIRED (one P1), round 2 PASS_WITH_MINORS. |
| NU1903, SQL-05 P1s, SQL-08 2026-12-21 | Transitive `Microsoft.Bcl.Cryptography` pin (10.0.16) clears the audit failure; the SQL compiler shares equal literal parameters and emits escaped `LIKE` and anchored `dateTrunc` with statement/parameter/pattern size caps; `IQueryEngine`, deny-by-default `GatewayApi` policy, atomic catalog snapshot, `GET /api/v1/catalog[/entities/{name}]`, `POST`/`QUERY /api/v1/query[/validate]`, Problem Details (ADR 0022); Q3-05 closed. Local gates: 531 non-SQL, 3 fixture-static, 11/11 real SQL; Q4 FAIL, Q4b FAIL, Q4c PASS_WITH_MINORS on `83b12f4`. |
| SQL-07 2026-12-02 | Runnable ASP.NET host: validated configuration, SQLite migration, last-active bootstrap, overlay import, introspection, atomic activation, exposed catalog, live/ready endpoints and the TS-06 trust boundary. Local gates: 478 non-SQL (10 consecutive runs), 3 fixture-static, 7/7 real SQL; Q3 FAIL, Q3b PASS_WITH_MINORS on `91d628e` (ADR 0021). |

## Carried over

Open deferred findings only, as post-v1 work, reopened on evidence or on an owner request (SQL-17 was the last v1 step): ID · severity · origin · SHA · description.

- **post-v1:** WC-06 · P3 · post-RC QA · `fb26c1f` · OData `$filter` forms documented as `501` (`any`/`all`, `geo.distance`,
  one-argument `isof`) return `400 odata.invalidQueryOption` because the parser rejects them before the translator's `501`
  path; map parser unsupported constructs to `501` without loosening the profile.
- **post-v1:** WC-07 · P3 · post-RC QA · `fb26c1f` · JSON Problem Details and MCP parse/schema failures recompute
  `totalErrors`/`truncated` from the capped 100-error list instead of carrying `CqmParseResult.TotalErrors`/`Truncated`.
- **post-v1:** WC-08 · P3 · post-RC QA · `fb26c1f` · MCP `413` responses (declared and chunked oversize bodies) lack
  `Cache-Control: no-store`; add it before returning and pin with a test.
- **post-v1:** WC-09 · P3 · post-RC QA · `fb26c1f` · a corrupt/truncated key file reports readiness `security-store-starting`
  instead of `security-key-mismatch` because `ControlStoreInitializer.Classify` misses `InvalidDataException`; still
  fail-closed. Map it with a test.
- **post-v1:** WC-10 · P3 · post-RC QA · `fb26c1f` · RFC 8707 resource narrowing requested at the token endpoint is checked as
  a subset of granted resources but not applied to the issued token audience; no security impact while one gateway is the
  single resource server. Apply the narrowed resource set on token issuance.
- **post-v1:** WC-11 · P3 · post-RC QA · `fb26c1f` · `eng/smoke_client.py` single-chunk 3 MiB `413` check is flaky on real
  Kestrel (connection can close before the response); related to S16-BODY. Make the raw client wait for the response or
  accept a reset as refusal and record the observed status.
- **post-v1:** WC-12 · P3 · post-RC QA · `fb26c1f` · host integration tests with 20 s readiness timeouts are fragile on a
  shared VM under disk/CPU contention; an EF migration blocked on I/O stalls all later host tests. Harden or isolate the
  startup waits on clean hardware.
- **post-v1:** REC-10 (half) · P3 · SQL-15 self-review · `9a86868` · log when a loose key-file permission is tightened (stray
  `<db>.keys.*.tmp` files are removed in SQL-16).
- **post-v1:** S16-BODY · P2 · SQL-16 QA r1/r2 · `66265cd`, `a9f5f6b` · the explicit read-time body cap of the MCP and JSON adapters
  (`ReadBoundedAsync`) is not proven by a test under TestServer (mutants e and f survive; another layer answers 413 there). The
  artifact smoke proves oversize chunked, declared and single-chunk bodies on real Kestrel; add a real-Kestrel test
  (`WebApplicationFactory.UseKestrel()` or a child process with a token) if the owner wants it in the fast tier. Related:
  the admin guard maps a chunked oversize form to 400 while a declared one gives 413 (R2-BODY-02).
- **post-v1 (SQL-16 QA, P3, `66265cd`/`a9f5f6b`):** configuration: scalar top-level typos (`Admin_BootstrapToken`) and
  transposed names in short sections are not detected, the near-miss rule can still reject a foreign variable such as
  `Auth__Authority` (CFG-04, CFG2-03); a bad edit of a live `appsettings*.json` can crash the process through the file watcher
  (CFG2-01); the no-config start prints a duplicated `IncludedSchemas` message with the parameter name. Packaging: the Docker
  build image tag `sdk:10.0` floats (PKG-05; pin by digest for the release); `smoke-artifact.sh` passes the admin token on the
  command line and keeps no cleanup of reaped pids (PKG-R2-04); no test ties `.dockerignore` to `COPY`, the unit's
  `ReadWritePaths` to the control-store path or `RestartPreventExitStatus` to exit code 78 (PKG-R2-07); the sample test pins the
  schema and exclusion lists by hand (PKG-07); links from archive copies of the guides to repository-only paths (DOC-10).
  Notices: the drift check is not wired into a gate (TPN-3), a deprecated `licenseUrl` stands for the licence of
  System.ComponentModel.Annotations (TPN-4), MIT/BSD texts and the SNI redistribution terms are not reproduced (TPN-R2-02,
  owner legal review), the NuGet cache location now follows `NUGET_PACKAGES` but the generator needs a restore (TPN-R2-03).
- **post-v1 (SQL-15 QA r1/r2, P3, `9a86868`/`5395602`; re-deferred by SQL-16, none blocks a required path):**
  - Operations: the failed-login audit row stands for a burst while the attempts after its last row are only in the log
    (LOG-R1-05, OAH-03); unapproved clients are reclaimed 15–30 minutes after registration, which can end a slow consent
    (OAH-02); rate limits and audit `remote` use the connection address behind an untrusted proxy (AUTH-1, OAH-05); the orphan
    migration-lock wait reports readiness `starting` (CS-05); the probe cache uses the wall clock (CS-R2-04); `execution.failed`
    maps to 422 (LOG-R1-06); the retry hint of `execution.sourceSchemaChanged` over JSON/OData (the MCP flag is fixed);
    a `*` wildcard category longer than a floor category (LOG-R2-03); the byte estimate undercounts boxing overhead, so
    permits × `MaxResultBytes` is a budget, not a hard memory bound (R2-AMP-01); emoji-only client names are refused
    (R2-OA-03); the admin cookie is not `Secure` when `PublicBaseUrl` is unset behind a TLS proxy (R2-OA-04); the consent
    CSP `form-action` for an IPv6 loopback redirect (R2-OA-05).
  - Test strength: leak test misses failure paths (revoked token, wrong approval token, hostile DCR) and the admin-login leg
    (LOG-R2-01 residual); MCP form-body leg passes without the option (OAH-08, R2-OA-06); blank-value overlay tests assert only
    "no exception" (R2-OA-07, R2-TEST-04); the log-line wait in the tampered-key test precedes the asserted state
    (R2-TEST-03); no test asserts that `ClearFailure` drops a stale blocking reason (CS-04, mutation r), the surrogate branch of
    `Truncate` (mutation n), read-only detection by the write-lock probe (mutation c; needs a non-root volume, see UAT), the
    `Cancel()` on a truncated read (mutation h of round 1, performance only); no cross-adapter load test (SC-05); no real
    permission-denied test (SC-06, UAT).
  - Equivalent mutant: skipping the "client has a token" check in the unused-client prune survives because the store refuses to
    delete a client that still has tokens (a swallowed `ConcurrencyException`); the check remains as defence in depth.
- **Post-v1 / reopen on evidence (accepted limits, documented in `docs/security.md`):** TS-08 ordinal hash policy and TS-09
  dotted identifiers; SEC-OA-10 revoke-all-sessions button; SEC-OA-11 absolute session lifetime; DOS-07 no rate limit on data
  routes; DOS-09 OData `$count` runs two statements; DRIFT-02/03 diagnostics after drift are bare codes; LOG-09 optional log
  fields; SC-04 no NuGet lock files; SC-09 xunit 2.x is flagged legacy.
- **Post-v1 / reopen on evidence (re-deferred M4/M5 P2/P3, unchanged by Milestone 6):** `Accept` `q=0` exclusions, typed NULL
  literal always `NVarChar`, `Accept-Query` missing on framework 401/405/500, every `BadHttpRequestException` mapped to 413 by
  the JSON adapter, no admission control for validate/body parsing, `IsIntegerExpression` syntactic only, `LIKE` patterns from
  non-literals not capped, `Query:DefaultPageSize` unused, HEAD/OPTIONS/trailing-slash tests, shallow `CatalogBoundaryTests`;
  M4 operations (two-step token revocation BO-R1-01, partial-failure semantics BO-R1-02/BO-R3-02/Q3-03-R3-01, dashboard
  per-client count BO-R1-04, check-then-apply race CAT-04, `Serve`/`TryServe` narrow catch CAT-05); M4 catalog (overlay marker
  on prune CAT-R3-02, overlay-log bound CAT-R3-03, no clear-overlay action, orphan revision after a failed first start,
  `Classify(Exception)` chain walk, login errors classified as transient after the grace); M4 test strength (hidden-field
  encoding, overlay upload CSRF, declared-Content-Length 413, the 30 s timeout, brute-force window and `Retry-After`: TA-01…03,
  TA-05…08, T3, T6–T13); DCR starvation is bounded and documented; no body cap beyond Kestrel's on authorize/token POST.
- **Post-v1 / reopen on evidence (M5 P3):** OData semantics (`concat` null as empty, `@alias` 501, `<Set>Type` not seeded
  OD-R2-03, `$format` on service document and `$metadata` OD-R2-04, `odata.metadata=full` T3-15, last page one row before the
  `Query:MaxRows` budget OD-03, name stability OD-05, `length()` trailing spaces OD-06, CSDL `Precision` for temporal types
  OD-07, `OData:PageSize` message OD-SEC-03, engine messages OD-SEC-02); MCP (MCP-R1-02 byte limit stricter than JSON, MCP-R2-01
  handler stricter than the schema for `5.0`/`1e1`, whitespace-only text and code points, MCP-R2-02 Origin values with
  path/query/userinfo); equivalence corpus breadth (EQ-R2-01/02, normalization hides scale/zone, fingerprint covers 7 of 12 tables,
  H4–H7, DOC-R2-02 read-only enforced by the operator-provisioned principal); test strength (T2-01…05, T2-07…09, T2-11, T2-12,
  T3-13…19, T-12, the Q4c-12 guard under the SQL-08 test).
- **post-v1 (SQL-17 QA r1/r2, P3, `ff511c6`/`82a3a70`):** archive file modes follow the builder's umask (M6-R1-01); a store fault
  in client registration answers 400 "not valid Unicode" and is not logged (M6-R1-03); no test ties `docs/odata.md`, the shipped
  pages or the archive docs set to the code (the smoke now checks the files exist); the no-configuration start repeats
  `IncludedSchemas` with a parameter suffix; OData skips entities without a usable key without a catalog-level hint; the
  `ReadBoundedAsync` size check remains unproven under TestServer (S16-BODY).
