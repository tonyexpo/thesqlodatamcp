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
| **SQL-15** | SQL-11, 14 | Threat model (§20), supply chain/secrets/errors review, bounded concurrent load, SQLite/crypto recovery, disk-full/permission/restart tests; triage TS-05/08/09/10 on evidence. Logs exclude tokens/literals/results/Markdown. | L |
| **SQL-16** | SQL-15 | Docker/Compose and self-contained Windows/Linux artifacts, sample DB/catalog/config, install/OAuth/catalog-authoring/backup/restore/upgrade/troubleshooting guides. Accept: clean installs and upgrades from real artifacts; restore to another host. | L |
| **SQL-17** | SQL-16 + all | RC: frozen artifact, complete suites, client/security matrix, capability docs, release notes, final adversarial review. Accept: every §29 row evidenced (table below); owner authorizes tag and release. | M |

### Handoff §29 acceptance crosswalk

| User outcome | Steps | Required proof |
| --- | --- | --- |
| Download release/container | SQL-16/17 | Install the frozen published artifact |
| Configure SQL Server + persistent SQLite | SQL-01/07/16 | New host, persisted volume, no source writes |
| Import optional Markdown/YAML | SQL-01/07/11 | Both input shapes and the no-overlay case |
| Start the app | SQL-07/16 | Readiness/liveness and failed-source behaviour |
| Authorize a real MCP client via OAuth | SQL-09/10/13 | Real client flow, not a mock token |
| Discover/inspect the catalog | SQL-01/08/12/13 | Hidden-object denial; type/key/relationship metadata |
| Entity and analytical queries without SQL | SQL-02–06/13 | Real fixture golden outputs and injection negatives |
| Equivalent base OData | SQL-12/14 | Client plus shared equivalence corpus |
| JSON `QUERY` or `POST` | SQL-08/14 | Both methods, same handler/result |
| Revoke a client in the backoffice | SQL-10/11/14 | Immediate denial, persistent revocation |
| Restart without losing OAuth/catalog | SQL-07/09/10/16 | SQLite/keys restored, valid and revoked states |
| Source cannot write; docs accurate | SQL-14–17 | Least-privilege proof, reviewed docs |
| Unsupported OData explicit; real clients | SQL-12–17 | Capability matrix and interoperability logs |
| Windows/Linux downloads work | SQL-16/17 | Clean-machine artifact smoke per OS |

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
- With the real OAuth flow over HTTPS, authorize one OData client and one MCP client with a token for their own resource
  and confirm the other resource refuses it (`/odata` vs `/mcp` audience).
- Confirm the SQL Server login used in production is `db_datareader` only (SQL-14 proves the gateway works and cannot
  write with such a login; provisioning it is the operator's step).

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
| Milestone 5 2026-12-22 | SQL-12 OData v1 adapter (ADR 0026, `docs/odata.md`), SQL-13 MCP Streamable HTTP adapter (ADR 0027), SQL-14 cross-adapter equivalence corpus and least-privilege proof. TS-01 wiring, Q3-06 and Q4c-12 closed. Local gates on `a5afc5c`: 909 non-SQL, 3 fixture-static, 18/18 real SQL; QA round 1 `ea33f0c` CHANGES_REQUIRED (one P1), round 2 PASS_WITH_MINORS. |
| NU1903, SQL-05 P1s, SQL-08 2026-12-21 | Transitive `Microsoft.Bcl.Cryptography` pin (10.0.16) clears the audit failure; the SQL compiler shares equal literal parameters and emits escaped `LIKE` and anchored `dateTrunc` with statement/parameter/pattern size caps; `IQueryEngine`, deny-by-default `GatewayApi` policy, atomic catalog snapshot, `GET /api/v1/catalog[/entities/{name}]`, `POST`/`QUERY /api/v1/query[/validate]`, Problem Details (ADR 0022); Q3-05 closed. Local gates: 531 non-SQL, 3 fixture-static, 11/11 real SQL; Q4 FAIL, Q4b FAIL, Q4c PASS_WITH_MINORS on `83b12f4`. |
| SQL-07 2026-12-02 | Runnable ASP.NET host: validated configuration, SQLite migration, last-active bootstrap, overlay import, introspection, atomic activation, exposed catalog, live/ready endpoints and the TS-06 trust boundary. Local gates: 478 non-SQL (10 consecutive runs), 3 fixture-static, 7/7 real SQL; Q3 FAIL, Q3b PASS_WITH_MINORS on `91d628e` (ADR 0021). |

## Carried over

Open deferred findings only, under the step that must handle them first: ID · severity · origin · SHA · description.

- **SQL-15:** TS-08/09/10 · P3 · QA 2026-11-02 · `dbe98fb` · ordinal hash policy, dotted identifiers, supply-chain
  automation — triaged design debt, reopen only on real evidence.
- **SQL-16:** Q3-07, Q3-13 · P3 · Q3 2026-12-02 · `bace3d4` · reject unknown top-level configuration sections and
  replace the unhandled options exception with a clean operator-facing startup error.
- **SQL-15:** QA8-04 · P3 · QA0 2026-11-30 · `d51c117` · ADR 0016's lock wording is stale; the implementation uses
  a per-thread schema. Correct during hardening.
- **SQL-15:** Q2c-03 · P3 · Q2c 2026-12-02 · `352f0e5` · DISTINCT with an explicit order key on a non-selected column
  reaches SQL Server and fails generically; return a stable `cqm.*` validation error.
- **SQL-15:** Q4c-06 · P3 · Q4c · `83b12f4` · Kestrel-bound test for undeclared-length request bodies.
- **SQL-15 (accepted limits from SQL-08 QA rounds; re-deferred from SQL-12 — Milestone 5 did not touch them):** `Accept` `q=0` exclusions, typed NULL literal always `NVarChar`,
  `Accept-Query` missing on framework 401/405/500, every `BadHttpRequestException` mapped to 413, no admission control for
  validate/body parsing, `IsIntegerExpression` syntactic only, `LIKE` patterns from non-literals not capped,
  `Query:DefaultPageSize` unused (page is required), `AdmissionWaitSeconds` not configurable, HEAD/OPTIONS/trailing-slash
  tests, shallow `CatalogBoundaryTests`.
- **SQL-15 (re-deferred from SQL-12/15):** M4 security P2 · M4 QA `da19c3d`/`b3d191f` · login rate limit shares one bucket per proxy when forwarded
  headers are untrusted (AUTH-1); the admin cookie follows the request scheme with no HTTPS enforcement (AUTH-2);
  anonymous failed logins are audited and can evict the 10,000-event history (AUTH-R2-01); CSP lacks `form-action 'self'`
  (AUTH-R3-01).
- **SQL-15:** M4 operations P2/P3 · revoking an approval token is two idempotent steps without compensation if the
  second fails outside a client abort (BO-R1-01); heavy admin operations have a 30 s linked timeout but partial-failure
  semantics are only documented (BO-R1-02, BO-R3-02, Q3-03-R3-01); the dashboard counts through a per-client listing
  (BO-R1-04); check-then-apply race window between concurrent administrators on one catalog (CAT-04); `Serve`/`TryServe`
  catch only argument and JSON exceptions (CAT-05).
- **SQL-15:** M4 catalog P3 · pruning may drop the newest overlay marker and bring an older uploaded overlay back
  (CAT-R3-02); the overlay log is bounded at the newest 50 rows plus one row per listed revision (CAT-R3-03, TA-04 fixed); no "clear uploaded
  overlay" action in v1; a failed first startup attempt can leave an orphan revision; `Classify(Exception)` walks only
  the first inner exception and has no unit test beyond the pure classifier; some permanent login errors classify as
  transient after the 3-attempt grace.
- **SQL-15:** M4 test-strength P3 · hidden-field HTML encoding is not pinned (mutation `Hidden()`); CSRF on overlay upload,
  declared Content-Length 413 and the 14 MiB cap, failed-login audit leakage, the 30 s timeout, the brute-force window
  and `Retry-After`, and some provider-message-leak assertions are loose (TA-01…03, TA-05…08, T3, T6–T13).
- **SQL-15 (re-deferred from SQL-12):** DCR starvation (bounded registrations can be exhausted by an anonymous caller), `SanitizeName` U+3164,
  no body cap beyond Kestrel's on authorize/token POST, key-file hygiene, fresh migration lock row under one minute —
  accepted v1 limits from checkpoint 1; reopen on evidence.

- **SQL-15 (M5 QA, `a5afc5c`):**
  - OD-SEC-01 · P2 · SQL-12 round 2 · `a5afc5c` · `execution.failed` is mapped to 400 and logged as an Information rejection (`ODataLog.QueryRejected`); only 5xx reach `QueryFailed` (the Q4c-05 pattern for OData).
  - T2-06 · P2 · SQL-12 round 2 · `a5afc5c` · UTC conversion and offset preservation of temporal `$filter` literals are not asserted at CQM level or on real SQL (only `Z` literals); mutation `UtcDateTime`→`DateTime` survives.
  - T2-10 · P2 · SQL-13 round 2 · `a5afc5c` · `describe_entities` relationships (and relationships to hidden targets) and the `relationship` match of `search_catalog` are never exercised over MCP or against the output schema.
- **SQL-15 (M5 QA P3, `a5afc5c`):**
  - OData semantics: `concat` null as empty string (documented); `@alias` refused with 501 (documented); `<Set>Type` is not seeded into the property-name set (OD-R2-03); `$format` on service document and `$metadata` is 400 (OD-R2-04, documented); `odata.metadata=full` accepted by `$format` but not by `Accept` (T3-15); the last reachable page ends one row before the `Query:MaxRows` budget (OD-03, documented); name stability under collisions (OD-05); `length()` trailing spaces (OD-06, documented); CSDL `Precision` for temporal types (OD-07).
  - OData configuration and logging: the `OData:PageSize` message when `MaxPageSize` or `MaxRows` is 1 (OD-SEC-03); engine messages are echoed verbatim and the leak test asserts nothing about leakage (OD-SEC-02).
  - MCP: lone surrogates surface as `server.error` (MCP-R1-01); the byte limit is stricter over MCP than over JSON (MCP-R1-02); handler stricter than the advertised schema for `5.0`/`1e1`, whitespace-only text and code points (MCP-R2-01); `McpOriginPolicy` accepts Origin values with path/query/userinfo (MCP-R2-02).
  - Equivalence corpus: no join, `distinct`, empty page, `includeTotalCount=false` case over real SQL (EQ-R2-01); error-equivalence comment overstated (EQ-R2-02); normalization hides scale/zone differences, fingerprint covers 7 of 12 tables, login cleanup (H4–H7); the executor enforces read-only only through the operator-provisioned principal (DOC-R2-02, documented design).
  - Test strength: MCP byte-limit test passes for another reason (T2-01); deep-filter test only reaches the 414 guard (T2-02); provider-text and `400 or 501` loose assertions (T2-03, T2-04); most 501 capability-matrix rows, `div`, guid/string/date keys, `Time`/`DateTimeOffset`/`Int64`/NaN wire values, `$top=0` and `$count=false`, the OData 500 path and several skip reasons are untested (T2-05, T2-07…09, T2-12, T3-19); no OAuth test for `/odata` (T2-11); weak method, schema-evaluation, ordering, inertness and no-argument-tool assertions (T3-13, 14, 16, 17, 18); `Q4c-12` guard is only run with the JSON adapter on in the SQL-08 test (the M5 guard covers all adapters); the production `RawTarget` branch is not exercised under TestServer (T-12).
