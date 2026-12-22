# QA status — thesqlodatamcp

Latest adversarial QA per step and the table of open or deferred findings. Severity P0–P3 as defined in
`AGENTS.md` (historical reports used critical/high/medium/low ≈ P0/P1/P2/P3). Round reports are not kept;
earlier dated reports are in Git history.

## Latest QA per step

| Scope | Reviewed SHA | Verdict | Notes |
| --- | --- | --- | --- |
| Milestone 1 foundation + QA repair gates | `f16f653` → fixes | CHANGES_REQUIRED, then fixed | TS-03/04/07, TS2-01/02, TS3-01/02/03 closed with regressions. |
| CQM structural slice (ADR 0016) | `2f63e58` | PASS | 359 tests incl. 2 real SQL integration; exact-source CI. |
| Phase A (SQL-A1…A4) | checkpoint A (`85d7eca` + docs) | PASS with findings | Returned SQL7-01 (medium) and SQL7-02/03/04 (low), all fixed in `89bbcef`. |
| Phase A′ (SQL7-01…04, SQL-A5, SQL-A6a) and SQL-01c | `d51c117` | **PASS_WITH_MINORS** | QA0 2026-11-30: 380 non-SQL, 3 fixture-static, 2/2 real SQL serialized; no P0/P1; QA8-01…05 deferred. |
| S0–S4 (SQL-00, SQL-01a/01b/01d/02a–02d) | `c8ca871` | **PASS_WITH_MINORS** | Q1 2026-12-02: 408 non-SQL, 3 fixture-static, 4/4 real SQL; Q1-01…06 recorded and fixed in `a52b932`. |
| Q1 fixes | `9e92ca8` | **PASS_WITH_MINORS** | Q1b 2026-12-02: 411 non-SQL, 64 probe assertions, 4/4 real SQL; all six fixes confirmed; Q1b-01/02 (P3 docs/test) closed after the round. |
| S5–S8 (SQL-03…06) | `352f0e5` | **PASS_WITH_MINORS** | Q2 FAIL on `02d21ca` (2 P1 + 8 P2/P3), Q2b FAIL (DISTINCT 145), Q2c PASS_WITH_MINORS: 433 non-SQL, 3 fixture-static, 6/6 real SQL; Q2c-03 deferred. |
| SQL-07 (host and lifecycle) | `91d628e` | **PASS_WITH_MINORS** | Q3 FAIL on `bace3d4` (2 P1: URI-form in-memory control store accepted; flaky configuration-test gate), both fixed in `91d628e`; Q3b PASS_WITH_MINORS: 478 non-SQL (10 consecutive full runs), 3 fixture-static, 7/7 real SQL; Q3c delta PASS_WITH_MINORS (two P3 docs notes fixed); Q3-03/05/06/07/09/10/13 and Q3b-06 deferred. |
| NU1903 pin, SQL-05 compiler P1s, SQL-08 (JSON/HTTP slice) | `83b12f4` | **PASS_WITH_MINORS** | Q4 on `ff9dce5` (1 P1 + 7 P2, fixed in `5bb1356`), Q4b on `5bb1356` (1 P1 + 4 P2, fixed in `83b12f4`), Q4c on `83b12f4`: no P0/P1 after verification (one reviewer P1 re-rated P2 by the verifier). Gates: 531 non-SQL (4 identical runs), 3 fixture-static, 11/11 real SQL serialized, format and links clean, 0 build warnings with NuGet audit on. Q3-05 closed; TS-01 closed for the JSON surface only; Q4c-01…12 deferred. |
| SQL-09 and SQL-10 (control-store security, standalone OAuth) | `f3a396c` | **PASS_WITH_MINORS** | QA checkpoint 1, three rounds (fixes `785ed2d`, `72e9122`, `f3a396c`): expiry, replay, rate-limit normalization, consent page, resource narrowing, WAL and stale-lock-safe migration, DB-failure classification; no P0/P1 after round 3. Carried-over Q4c-01…05, 07…11, REL-NAME, DCR, Q3-09 closed. |
| SQL-11 (protected backoffice) | `b3d191f` | **PASS_WITH_MINORS** | QA checkpoint 2, three rounds on `303285e`, `b54a206`, `da19c3d`. Round 1: one P1 (CAT-01, restart dropped the uploaded overlay and re-exposed hidden entities) and P2s, fixed in `b54a206`; round 2: no P0/P1, rollback/atomic-activation P2s fixed in `da19c3d`; round 3: no P0/P1, three P2s fixed in `b3d191f` (TA-04 overlay-log trim, CAT-R3-01 corrupt validation JSON, BO-R3-01 abort-split revocation). Fixes after round 3 are verified by local gates and regression tests only (3-round limit). Gates on `b3d191f`: 718 non-SQL, 3 fixture-static, 16/16 real SQL serialized, format and links clean, 0 build warnings; flakiness probe 98/98 ×3 on `da19c3d`. Q3-03 and Q3-10 and ADR-0014-LIM closed; the rest deferred as below. |
| SQL-12, SQL-13, SQL-14 (OData, MCP, equivalence and least privilege) | `a5afc5c` | **PASS_WITH_MINORS** | QA checkpoint 3, two rounds. Round 1 on `ea33f0c`: one P1 (OD-01, a bare Boolean `$filter` compiled to invalid T-SQL) and confirmed P2s (and/or depth, TimeOfDay precision, `$count` Accept, page-size validation with OData off, filter-to-CQM coverage, outputSchema negative control, EDM rules, paging boundary, keyed view), fixed in `a5afc5c` with regression tests (incl. real SQL). Round 2 on `a5afc5c`: no P0/P1; three P2 (OD-SEC-01, T2-06, T2-10) and the P3 below deferred. Gates on `a5afc5c`: 909 non-SQL (Core 278, Integration 401, Persistence 77, SqlServer 152, Protocol 1), 3 fixture-static, 18/18 real SQL serialized, format and links clean, 0 build warnings; flakiness probe (OData, MCP, OAuth) 199/199 ×3; 18 of 18 mutation probes killed (round 1: 11 of 12, the substring-rebase survivor now killed). TS-01 wiring, Q3-06 and Q4c-12 closed. |

## Open and deferred findings

| ID | Severity | Origin / SHA | Description | Target step | State |
| --- | --- | --- | --- | --- | --- |
| TS-02 | P1 | QA 2026-11-02 / `dbe98fb` | `IncludedSchemas`/`ExcludedObjects` SQL-side options, cross-boundary FK behaviour and startup validation. | — | FIXED in S1 |
| TS-06 | P1 | QA 2026-11-02 / `dbe98fb` | Proxy trust list, empty-admin-token denial, MCP Origin policy, startup validation. | SQL-07 | FIXED in SQL-07 (policy/service tested; endpoint enforcement SQL-13) |
| TS-01 wiring | P1 | QA 2026-11-02 / `dbe98fb` | `CatalogReadView` must back every public catalog/query surface. | SQL-12/13 | FIXED in SQL-12/13 (OData and MCP read only `ICatalogSnapshot`/`CatalogReadView`; `CatalogBoundaryTests` green) |
| TS-05 | P2 | QA 2026-11-02 / `dbe98fb` | Unusual metadata diagnostics and named warnings. | — | FIXED in S1 |
| REL-NAME | P2 | ADR 0011 audit 2026-08-22 | Overlay vs FK relationship name collision needs a rule. | SQL-04 | FIXED in SQL-09 (ADR 0023 rule) |
| ADR-0014-LIM | P2 | ADR 0014 | Unbounded active-revision materialization; single-caller bootstrap. | SQL-11 | FIXED in SQL-11 (`PruneRevisions`, floor 3, ADR 0025) |
| DCR | P2 | ADR 0003 spike | No RFC 7591 registration in OpenIddict; needs a bounded, tested endpoint. | SQL-10 | FIXED in SQL-10 (bounded public-client registration, ADR 0024) |
| TS-08/09/10 | P3 | QA 2026-11-02 / `dbe98fb` | Ordinal hash policy, dotted identifiers, supply-chain automation. | SQL-15 | DEFERRED |
| QA8-01 | P2 | QA0 2026-11-30 / `d51c117` | External-server mode ran the two real-SQL test classes in parallel against the fixed test database. | — | FIXED in S0 (non-parallel collection) |
| QA8-02 | P2 | QA0 2026-11-30 / `d51c117` | `CqmJson.Serialize` kept the 64-level writer, so a query accepted with `MaxJsonDepth > 64` could not round-trip. | — | FIXED in S4 (`Serialize(query, limits)` overload and regression test) |
| QA8-03 | P2 | QA0 2026-11-30 / `d51c117` | Raising `MaxJsonDepth` exposes quadratic path-string memory/time; a sub-1 MiB deep document can exhaust memory. The default depth is safe. | — | FIXED in SQL-07: the host exposes no depth setting and rejects unknown `Query:*` keys |
| QA8-04 | P3 | QA0 2026-11-30 / `d51c117` | ADR 0016 says CQM schema evaluation is serialized with a lock; the implementation uses a per-thread schema. Behaviour is safe; the wording is stale. | SQL-15 | DEFERRED — documentation hardening |
| QA8-05 | P3 | QA0 2026-11-30 / `d51c117` | `CatalogBoundaryTests` inspected only exported/public members. | — | FIXED in S4 (internal members now inspected) |
| Q1-01 | P2 | Q1 2026-12-02 / `c8ca871` | FK-exclusion warnings repeated hidden target names into the persisted technical-catalog JSON, contradicting ADR 0017 item 4. | — | FIXED in `a52b932` (masked message + serializer assertion) |
| Q1-02 | P3 | Q1 2026-12-02 / `c8ca871` | Structural alias/field errors stopped at the expression path, not `.field`/`.alias`. | — | FIXED in `a52b932` (leaf-exact paths) |
| Q1-03 | P3 | Q1 2026-12-02 / `c8ca871` | Some defensive projection failures did not name `schema.object`. | — | FIXED in `a52b932` (named wrapper) |
| Q1-04 | P3 | Q1 2026-12-02 / `c8ca871` | TS-02/TS-05 docs, ADR 0009 supersession and SQL-00 state were inconsistent. | — | FIXED in `a52b932` (docs realigned) |
| Q1-05 | P3 | Q1 2026-12-02 / `c8ca871` | `CqmQueryLimits.DefaultPageSize` was never used. | — | FIXED in `a52b932` (removed) |
| Q1-06 | P3 | Q1 2026-12-02 / `c8ca871` | Checkpoint C table-driven name coverage was only separate facts. | — | FIXED in `a52b932` (Theory table added) |
| Q1b-01 | P3 | Q1b 2026-12-02 / `9e92ca8` | ADR 0018/0019 bodies still said "pending Q1" while the status was Accepted. | — | FIXED (acceptance text updated) |
| Q2-01 | P1 | Q2 2026-12-02 / `02d21ca` | Implicit key ordering made every grouped/aggregate/distinct query without `orderBy` fail at SQL Server. | — | FIXED in `c9261c0` (placeholder order / `cqm.orderRequired`) |
| Q2-02 | P1 | Q2 2026-12-02 / `02d21ca` | `dateTrunc` on `time` returned `datetime` and crashed `TimeSpan.Parse`. | — | FIXED in `c9261c0` (rejected by typing; executor also maps conversion failures) |
| Q2-03 | P2 | Q2 2026-12-02 / `02d21ca` | `avg(int / int)` was not cast because `divide` was not treated as integer. | — | FIXED in `c9261c0` |
| Q2-04 | P2 | Q2 2026-12-02 / `02d21ca` | `sum(smallint)` declared `int16` while SQL returns `int`. | — | FIXED in `c9261c0` (int64 + bigint cast) |
| Q2-05 | P2 | Q2 2026-12-02 / `02d21ca` | `coalesce` did not promote mixed numeric types. | — | FIXED in `c9261c0` |
| Q2-06 | P2 | Q2 2026-12-02 / `02d21ca` | `MaxResultBytes` was applied after materializing a large value. | — | FIXED in `c9261c0` (chunked bounded read) |
| Q2-07 | P2 | Q2 2026-12-02 / `02d21ca` | HAVING group-by completeness was not validated. | — | FIXED in `c9261c0` |
| Q2-08 | P3 | Q2 2026-12-02 / `02d21ca` | A literal could be used as an order key. | — | FIXED in `c9261c0` |
| Q2-09 | P3 | Q2 2026-12-02 / `02d21ca` | Aggregate only in `orderBy` was not classified as analytical. | — | FIXED in `c9261c0` |
| Q2-10 | P3 | Q2 2026-12-02 / `02d21ca` | LEFT JOIN fields were declared non-nullable. | — | FIXED in `c9261c0` |
| Q2-11 | P3 | Q2 2026-12-02 / `02d21ca` | `dateTrunc` units were provider-checked, not CQM-checked. | — | FIXED in `c9261c0` |
| Q2-12 | P3 | Q2 2026-12-02 / `02d21ca` | `nextOffset` was null on byte-truncated pages. | — | DECIDED in `c9261c0` and documented in ADR 0020 |
| Q2-13 | P3 | Q2 2026-12-02 / `02d21ca` | `divide` hid zero with `NULLIF`, diverging from SQL semantics. | — | FIXED in `c9261c0` |
| Q2-14 | P3 | Q2 2026-12-02 / `02d21ca` | Real-SQL tests lacked typed-value and row-budget assertions. | — | FIXED in `c9261c0`/`352f0e5` (typed values, row budget); timeout/mid-flight remain probe-only |
| Q2b-01 | P1 | Q2b 2026-12-02 / `1ff34ff` | DISTINCT without `orderBy` emitted `ORDER BY (SELECT NULL)` and failed with SQL 145. | — | FIXED in `352f0e5` (`ORDER BY 1 ASC`; real-SQL test) |
| Q2b-02 | P3 | Q2b 2026-12-02 / `1ff34ff` | A single oversized value returned an empty page with the same `nextOffset`. | — | FIXED in `352f0e5` (`execution.resultTooLarge`) |
| Q2b-03 | P3 | Q2b 2026-12-02 / `1ff34ff` | `docs/cqm.md` still described the implemented engine as future work. | — | FIXED in `352f0e5` and Q2c doc pass |
| Q2c-03 | P3 | Q2c 2026-12-02 / `352f0e5` | DISTINCT with explicit ordering on a non-selected column fails at SQL with a generic error. | SQL-15 | DEFERRED — return a stable `cqm.*` error in hardening |
| Q3-01 | P1 | Q3 2026-12-02 / `bace3d4` | URI-form in-memory SQLite DSNs bypassed the control-store durability check and the host reported ready with non-durable state. | — | FIXED in `91d628e` (memory/URI forms and directory paths rejected) |
| Q3-02 | P1 | Q3 2026-12-02 / `bace3d4` | `GatewayConfigurationTests` was flaky; `WebApplicationFactory` masked the validation error with `ObjectDisposedException`. | — | FIXED in `91d628e` (direct host pipeline; 10 full + 20 configuration runs clean) |
| Q3-03 | P2 | Q3 2026-12-02 / `bace3d4` | All source failures (including permanent login/permission errors) are classified as transient and retried indefinitely. | SQL-11 | FIXED in SQL-11 (login/permission codes, 3-attempt grace, ADR 0025) |
| Q3-04 | P2 | Q3 2026-12-02 / `bace3d4` | A control-store path that is a directory was accepted and retried as unavailable. | — | FIXED in `91d628e` |
| Q3-05 | P2 | Q3 2026-12-02 / `bace3d4` | `Query:MaxAggregates` is validated but never mapped into `CqmQueryLimits`. | — | FIXED in SQL-08 (`CqmLimits.MaxAggregates` enforced in the binder; config wiring test) |
| Q3-06 | P3 | Q3 2026-12-02 / `bace3d4` | `McpOriginPolicy` is registered but not attached to an endpoint (none exists yet). | SQL-13 | FIXED in SQL-13 (endpoint filter, Origin matrix tests) |
| Q3-07 | P3 | Q3 2026-12-02 / `bace3d4` | Unknown top-level configuration sections are ignored; all nine known sections reject unknown keys. | SQL-16 | DEFERRED — deployment hardening |
| Q3-08 | P3 | Q3 2026-12-02 / `bace3d4` | `BootstrapFileTooLarge` and two other log events had no call site. | — | FIXED in `91d628e` (unused events removed; file-too-large emitted) |
| Q3-09 | P3 | Q3 2026-12-02 / `bace3d4` | The SQLite control store is created with `0644` permissions. | SQL-09 | FIXED in SQL-09 (file permissions before keys) |
| Q3-10 | P3 | Q3 2026-12-02 / `bace3d4` | A corrupt stored revision fails safely but `ImportIfChanged` never rebuilds it. | SQL-11 | FIXED in SQL-11 (admin recover/refresh) |
| Q3-11 | P3 | Q3 2026-12-02 / `bace3d4` | The spoofed-forwarding test asserted only the static base URL. | — | FIXED in `91d628e` (also asserts `ForwardedHeaders.None`) |
| Q3-12 | P3 | Q3 2026-12-02 / `bace3d4` | Overlay import runs after introspection, contrary to the handoff's step order. | — | DOCUMENTED in ADR 0021 (validation needs the physical catalog) |
| Q3-13 | P3 | Q3 2026-12-02 / `bace3d4` | Configuration failure aborts with an unhandled exception instead of a clean operator message. | SQL-16 | DEFERRED — packaging/UX hardening |
| Q3b-01 | P3 | Q3b 2026-12-02 / `91d628e` | Placeholder-token guard was unreachable behind the length rule. | — | FIXED (placeholder rule evaluated first) |
| Q3b-02 | P3 | Q3b 2026-12-02 / `91d628e` | Architecture listed overlay import before introspection. | — | FIXED |
| Q3b-03 | P3 | Q3b 2026-12-02 / `91d628e` | The empty-schema test exercised an empty entry, not an empty list. | — | FIXED (direct validator test) |
| Q3b-04 | P3 | Q3b 2026-12-02 / `91d628e` | The startup probe built the app outside its try/finally. | — | FIXED |
| Q3b-05 | P3 | Q3b 2026-12-02 / `91d628e` | Substring `:memory:` detection could reject a legitimate path. | — | FIXED (exact/URI-mode checks) |
| Q3b-06 | P3 | Q3b 2026-12-02 / `91d628e` | A control-store path with a missing parent directory retries indefinitely. | — | DOCUMENTED as a deliberate trade-off in ADR 0021 |
| Q1b-02 | P3 | Q1b 2026-12-02 / `9e92ca8` | The named projection error had no automated regression assertion. | — | FIXED (unit test asserts the entity name) |
| Q4-01 | P1 | Q4 2026-12-21 / `ff9dce5` | Nested `dateTrunc` re-embedded its argument, so the compiled SQL grew exponentially from a small request. | — | FIXED in `5bb1356` (single-reference forms, size bound) |
| Q4-02 | P2 | Q4 2026-12-21 / `ff9dce5` | `dateTrunc` of `datetimeoffset` silently lost the offset. | — | FIXED in `5bb1356` (typed as `datetime`; offset behaviour documented in ADR 0022) |
| Q4-03 | P2 | Q4 2026-12-21 / `ff9dce5` | A whitespace-only schema/object part in an entity reference ended in a 500. | — | FIXED in `5bb1356` (binder and route reject it; tests) |
| Q4-04 | P2 | Q4 2026-12-21 / `ff9dce5` | Problem Details error lists were not capped. | — | FIXED in `5bb1356` (100 entries, `totalErrors`/`truncated`) |
| Q4-05 | P2 | Q4 2026-12-21 / `ff9dce5` | `Query:MaxAggregates` wiring and the `1e400` literal case were untested or loose; hidden-relationship and `publicGuide` paths had no host test. | — | FIXED in `5bb1356` |
| Q4-06 | P2 | Q4 2026-12-21 / `ff9dce5` | Long `LIKE` needles failed at SQL Server with a generic error. | — | FIXED in `5bb1356`/`83b12f4` (1,900-character cap → `cqm.limitExceeded`) |
| Q4b-01 | P1 | Q4b 2026-12-21 / `5bb1356` | The SQL size bound applied per expression, not to the whole statement. | — | FIXED in `83b12f4` (statement budget checked while assembling) |
| Q4b-02 | P2 | Q4b 2026-12-21 / `5bb1356` | No check against the 2,100-parameter limit of SQL Server. | — | FIXED in `83b12f4` (2,000 distinct parameters → `cqm.limitExceeded`) |
| Q4b-03 | P2 | Q4b 2026-12-21 / `5bb1356` | A broad `catch` in `Prepare()` could mask gateway bugs as `cqm.literalTypeInvalid`. | — | FIXED in `83b12f4` (conversion errors caught only around literal conversion) |
| Q4b-04 | P2 | Q4b 2026-12-21 / `5bb1356` | `deserializationFailed` echoed parser text; the NaN/∞ writer guard and the pattern cap were untested outside real SQL. | — | FIXED in `83b12f4` |
| Q4c-01 | P2 | Q4c 2026-12-21 / `83b12f4` | Alias references in HAVING/ORDER BY re-compile the whole select expression every time (no memoization), and each reference copies a long literal. A request below 1 MiB can burn seconds of CPU and GBs of transient allocation in `Compile()`/`Validate()` before admission; the SQL-text caps do not see it. Reviewer rated P1; the verifier re-rated P2 (pre-existing, deny-by-default means no caller can reach it until SQL-10). Not measured. | SQL-09 | FIXED in SQL-09 |
| Q4c-02 | P2 | Q4c 2026-12-21 / `83b12f4` | The shipped deny-by-default host wiring is never tested: every JSON test overrides authentication. | SQL-09 | FIXED in SQL-09 |
| Q4c-03 | P2 | Q4c 2026-12-21 / `83b12f4` | No test pins `MaxSqlLength` (raising it to 262,144 keeps everything green) and none covers the narrowed `AddLiteral` catch (Date/Guid/Binary/Int16 mismatches). | SQL-09 | FIXED in SQL-09 |
| Q4c-04 | P2 | Q4c 2026-12-21 / `83b12f4` | Real-SQL `dateTrunc` assertions cannot tell minute/second from hour (data at 09:00:00), and no early-date case proves the anchor avoids `DATEDIFF` overflow. | SQL-09 | FIXED in SQL-09 |
| Q4c-05 | P2 | Q4c 2026-12-21 / `83b12f4` | Source failures (`execution.failed`, 422/499) are logged as `Query rejected` / `category=validation` at Information; only 5xx reach `Query failed`. The rejected/failed log events are untested. | SQL-09 | FIXED in SQL-09 |
| Q4c-06 | P3 | Q4c 2026-12-21 / `83b12f4` | The chunked-body test does not prove an undeclared `Content-Length`; TestServer cannot exercise the Kestrel body-size feature. | SQL-15 | DEFERRED — with the Kestrel-socket tests. |
| Q4c-07 | P3 | Q4c 2026-12-21 / `83b12f4` | `Accept` tie-break returns `application/json` when both types have equal q, contradicting the ADR text; no two-type Accept test. | SQL-09 | FIXED in SQL-09 |
| Q4c-08 | P3 | Q4c 2026-12-21 / `83b12f4` | The handler's own 500 path drops `Accept-Query`; the 500 test does not assert code, header or log event. Client aborts during body read are logged as Error. | SQL-09 | FIXED in SQL-09 |
| Q4c-09 | P3 | Q4c 2026-12-21 / `83b12f4` | Body-error tests accept 400 or 422; nested unknown properties and the 499 row are untested. | SQL-09 | FIXED in SQL-09 |
| Q4c-10 | P3 | Q4c 2026-12-21 / `83b12f4` | Escaped-`LIKE` integration cases are all negative; no positive control with data that contains `%`, `_` or `[`. | SQL-09 | FIXED in SQL-09 |
| Q4c-11 | P3 | Q4c 2026-12-21 / `83b12f4` | Comments say `dateTrunc` minute/second reference the argument twice; the SQL references it three times. | SQL-09 | FIXED in SQL-09 |
| Q4c-12 | P3 | Q4c 2026-12-21 / `83b12f4` | Deny-by-default is per-endpoint opt-in; a future adapter that forgets `RequireAuthorization` would be anonymous. | SQL-12 | FIXED in SQL-12/13 (endpoint-enumeration guard with all adapters on) |
| M4-AUTH | P2/P3 | M4 QA / `da19c3d` | Login rate limit is one bucket behind an untrusted proxy (AUTH-1); admin cookie has no HTTPS enforcement (AUTH-2); anonymous failed logins can evict the audit history (AUTH-R2-01); CSP lacks `form-action` (AUTH-R3-01). | SQL-12/15 | DEFERRED |
| M4-OPS | P2/P3 | M4 QA / `da19c3d` | Two-step approval-token revocation without compensation (BO-R1-01), partial-failure and timeout semantics (BO-R1-02, BO-R3-02, Q3-03-R3-01), dashboard per-client count (BO-R1-04), check-then-apply race (CAT-04), narrow catch in `Serve`/`TryServe` (CAT-05). | SQL-15 | DEFERRED |
| M4-CAT | P3 | M4 QA / `da19c3d` | Pruning can drop the newest overlay marker (CAT-R3-02); no clear-uploaded-overlay action; orphan revision after a failed first startup; `Classify(Exception)` chain walk untested. | SQL-15 | DEFERRED |
| M4-TEST | P3 | M4 QA / `da19c3d` | Test-strength gaps (TA-01…03, TA-05…08, T3, T6–T13), including unpinned hidden-field encoding; "browser tests" are HTTP-level, real-browser check is Milestone 4 UAT (T-07). | SQL-15 / UAT | DEFERRED |
| CAT-01, CAT-04…06, Q3-03-R1, CAT-R2-01, BO-R2-02, TA-04, CAT-R3-01, BO-R3-01 | P1/P2 | M4 QA rounds 1–3 | Restart dropped the uploaded overlay; startup loop overwrote admin activations; recover did not repair a not-ready gateway; permanent rejection retried forever; rollback undone by restart; non-atomic activation; overlay-log trim lost listed revisions; corrupt validation JSON broke the revision list; revocation split by a client abort. | SQL-11 | FIXED in `b54a206`, `da19c3d`, `b3d191f` |
| OD-SEC-01 | P2 | M5 QA round 2 / `a5afc5c` | OData maps `execution.failed` to 400 and logs it as an Information rejection instead of a failure (Q4c-05 pattern). | SQL-15 | DEFERRED |
| T2-06 | P2 | M5 QA round 2 / `a5afc5c` | UTC conversion and offset preservation of temporal `$filter` literals are untested (mutation survives). | SQL-15 | DEFERRED |
| T2-10 | P2 | M5 QA round 2 / `a5afc5c` | `describe_entities` relationships and hidden relationship targets are never exercised over MCP. | SQL-15 | DEFERRED |
| M5-P3 | P3 | M5 QA rounds 1–2 / `a5afc5c` | OData semantics notes (concat NULL, `@alias` 501, `$format` on metadata, paging depth, name stability, CSDL Precision), MCP schema/handler drift and Origin strictness, equivalence-corpus breadth and normalization, test-strength gaps (full list in the backlog `Carried over`). | SQL-15 | DEFERRED |
