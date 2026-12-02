# ADR 0020 — CQM normalization, planning, compilation, and execution

- **Status:** Accepted (2026-12-02, after Q2/Q2b/Q2c)
- **Date:** 2026-12-02

## Context

Checkpoint C ended with a bound, typed-agnostic CQM. SQL-03–06 add the executable engine: deterministic
normalization, provider-independent type inference, join/grouping planning, one parameterized SQL Server
`SELECT`, and ADO.NET execution with limits and a compact envelope. The product boundary remains read-only and
one query = one `SELECT`; every literal is a parameter and every identifier is resolved from the catalog.

## Decision

- **Normalization.** `CqmNormalizer` flattens nested `and`/`or`, removes double negation, and recursively
  normalizes functions/aggregates. It is semantics-preserving and idempotent; literals and field names are
  untouched.
- **Typing.** `CqmTypeChecker` resolves every field from the bound catalog, infers literal types, applies v1
  numeric promotion (double > decimal > int64), string/temporal/guid comparability, nullability propagation,
  aggregate result types, and rejects incompatible or unsupported operations with `cqm.typeMismatch` /
  `cqm.capabilityUnsupported` and exact paths. Integer division keeps integer semantics; `average` of an
  integer is decimal and the compiler casts it.
- **Planning.** `CqmQueryPlanner` classifies analytical queries, enforces group-by completeness for selected and
  ordered non-aggregate expressions, rejects analytical queries without an explicit projection, and validates
  explicit joins as equality/conjunctions that connect the new source to an earlier one. Join priority itself is
  decided by `CqmBinder` (explicit `on` > named > one unambiguous relationship); cycles and disconnected joins
  cannot be represented by the prior-source rule.
- **Compilation.** `SqlServerQueryCompiler` emits exactly one `SELECT` from a plan. Catalog identifiers are
  bracket-quoted and escaped, output aliases are quoted, literals become typed `SqlParameter`s, aliases in
  `HAVING`/`ORDER BY` are expanded to their select expression, and paging uses parameterized `OFFSET/FETCH`.
  A requested total count is a separate controlled `COUNT_BIG(*)` over the unpaged query. `dateTrunc` compiles
  to `DATEADD/DATEDIFF` so it works on the supported 2019+ range rather than only SQL Server 2022's
  `DATETRUNC`.
- **Execution.** `SqlServerQueryExecutor` binds, plans, compiles, and executes over ADO.NET. It owns a
  `SemaphoreSlim` permit released in `finally`, propagates cancellation and command timeout, bounds rows and
  result bytes **while reading** (strings/binary are chunked up to the remaining budget), returns the compact
  column/rows/page/metadata/warnings envelope, and maps failures to stable `execution.*` codes without SQL,
  connection strings, literal values, or source data. A hidden or unknown entity remains indistinguishable, and
  the source identity is expected to be read-only.
- **Paging/order and division.** When `orderBy` is omitted, a keyless or analytical/distinct query uses a stable
  `ORDER BY (SELECT NULL)` for offset zero (or `ORDER BY 1` for a DISTINCT query, because SQL Server 145 requires
  order items in the select list); a nonzero offset on a keyless/analytical/distinct query is rejected with
  `cqm.orderRequired`. `nextOffset` advances by the returned row count whenever the page is full or
  truncated by a budget, so a byte/row-truncated page remains resumable; a single value larger than the whole
  budget fails explicitly with `execution.resultTooLarge` instead of returning an empty, unresumable page.
  Division by zero is not hidden with `NULLIF`; the provider error is mapped to `execution.failed`.

## Consequences

- M2 now ends at a library-level engine, not a runnable host: SQL-07+ remains Milestone 3.
- Integer arithmetic/division and `average` follow SQL Server semantics; temporal precision follows the
  provider's own types. Unsupported provider behavior fails explicitly instead of being approximated.
- `MaxResultBytes` truncates while reading and reports `result.truncated`; `page` limits returned rows, not
  source scan cost, so administrators still need query timeouts and database-side budgets.
- The compiler is provider-specific by design; PostgreSQL/MySQL/ODBC dialects remain post-v1 and must reuse the
  same plan/CQM boundary.
- Total count is one extra controlled operation, never a second user-controlled query.

## Acceptance evidence

Local: warning-free build; 433 non-SQL tests; 3 fixture-static; 6 real SQL integration tests on SQL Server 2025
(`sql1`), including entity, analytical, joined, truncated-byte, page, cancelled and source-down cases; formatter
and Markdown links pass. Q2 and the focused Q2b/Q2c rounds accepted this ADR on 2026-12-02; no P0/P1 remained.
