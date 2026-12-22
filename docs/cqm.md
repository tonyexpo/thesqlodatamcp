# Canonical Query Model v1

> Links to decisions, the backlog, status and QA pages resolve in the source repository, not in a release archive.

The Canonical Query Model (CQM) is the one versioned, provider-neutral read-query contract that every protocol adapter produces. MCP, OData, JSON, and HTTP `QUERY` syntax never reaches the SQL Server provider directly.

The normative contract is the strict JSON Schema at [`src/TheSqlODataMcp.Core/Cqm/Schemas/cqm.v1.schema.json`](../src/TheSqlODataMcp.Core/Cqm/Schemas/cqm.v1.schema.json), also exposed at runtime by `CqmSchema.Json` / `CqmJson.SchemaJson`. ADR [0016](./decisions/0016-cqm-v1-contract.md) records the design and its boundaries.

## Shape

```json
{
  "version": "1.0",
  "from": { "entity": "sales.Invoices", "alias": "i" },
  "joins": [],
  "select": [
    { "expression": { "field": "i.Id" }, "alias": "invoiceId" }
  ],
  "where": null,
  "groupBy": [],
  "having": null,
  "orderBy": [
    { "expression": { "field": "i.NetAmount" }, "direction": "desc" }
  ],
  "distinct": false,
  "page": { "limit": 100, "offset": 0 },
  "includeTotalCount": false
}
```

`distinct: true` returns each distinct row of the projection; its `orderBy` may only use expressions or aliases the projection selects (`cqm.distinctOrderNotSelected` otherwise).

`version`, `from`, and `page` are always required. `page` bounds returned pagination, not database work: source scans,
joins, aggregates and total counts still consume source resources even though binding, typing, normalization,
planning, compilation and execution are implemented.

## Expressions

Each expression is exactly one of:

- a field reference: `{ "field": "i.NetAmount" }`;
- a literal or typed literal: `{ "value": 1000 }`, `{ "value": "2026-01-01", "type": "date" }`;
- an alias reference, only in `having` and `orderBy`: `{ "alias": "totalAmount" }`;
- an operator application: `{ "operator": "multiply", "arguments": [...] }`;
- a function application: `{ "function": "dateTrunc", "arguments": [...] }`;
- an aggregate: `{ "aggregate": "sum", "expression": {...}, "distinct": false }`.

The v1 operator, function, aggregate, and canonical scalar vocabularies are exactly the handoff's lists. Canonical names stay provider-neutral; `unknown` is not a valid declared literal type.

## Validation boundary

`CqmJson.Deserialize(json)` runs, in order:

1. strict JSON parsing, including rejection of duplicate property names and unpaired UTF-16 surrogates;
2. the published JSON Schema (unknown properties, shape, required fields, enums, page bounds, typed-literal compatibility);
3. strict typed construction (`JsonUnmappedMemberHandling.Disallow`), including range checks for numeric literals and canonical/parseable checks for typed temporal, GUID, and binary literals;
4. `CqmValidator` for catalog-independent rules: alias uniqueness/scope, alias-reference context, v1 join-condition shape, operator/function/aggregate arity, aggregate nesting/placement, `having` classification, and division by a literal zero.

Schema diagnostics filter evaluator branch noise so each reported path points at an actionable location. Valid `double`/`json` literals outside decimal range are preserved end to end; the schema evaluator receives a sanitized numeric copy only to avoid a `JsonSchema.Net` decimal-conversion limitation. Errors are collected as stable `code`/`path`/`message` values (`CqmValidationError`) instead of throwing one violation at a time.

## Server request limits

The schema documents the default maximum widths and page size, and the server enforces them before schema
evaluation. Byte, token, JSON-depth and expression-depth budgets are server-side and cannot be expressed in the
published schema.

| Limit | Default |
| --- | --- |
| Request size | 1 MiB (UTF-8 bytes) |
| JSON nesting | 64 levels |
| JSON tokens | 200,000 |
| `select` items | 1,000 |
| `joins` | 8 |
| `groupBy` expressions | 12 |
| `orderBy` keys | 12 |
| Operator/function `arguments` | 100 |
| `page.limit` | 5,000 |
| Expression nesting | 20 |
| Aggregates (select, having, orderBy) | 20 (`Query:MaxAggregates`, enforced at binding) |

The server verdict is authoritative: a client that validates against `cqm.v1.schema.json` alone may accept a
document that the server rejects under a tighter configured budget. `literal.value` carries caller data, not query
structure, so property names inside it do not trigger the query-width limits; the global byte, token and depth
bounds still apply.

Catalog entity/field/relationship resolution, type inference, expression normalization, group-by completeness,
join-priority resolution, SQL compilation and execution are implemented in Milestone 2 (`CqmBinder`,
`CqmTypeChecker`, `CqmNormalizer`, `CqmQueryPlanner`, `SqlServerQueryCompiler`, `SqlServerQueryExecutor`). The HTTP
OAuth, backoffice and the OData/MCP adapters remain Milestone 4+. The JSON/HTTP adapter (SQL-08) accepts CQM documents
over `POST`/`QUERY /api/v1/query` and validates them at `/api/v1/query/validate`, but every route is denied until the OAuth
step authenticates callers.

## Text matching and date truncation

`contains`, `startsWith` and `endsWith` match literally: `%`, `_`, `[` and `\` in the pattern are escaped, trailing
spaces are significant and an empty pattern matches every non-null value. Case and accent sensitivity follow the source
column's collation. `dateTrunc` returns a `datetime2`; `week` starts on Monday regardless of the server's `DATEFIRST`.
Equal literals share one SQL parameter. See [ADR 0022](decisions/0022-json-http-api.md).

## Join shape

A v1 join carries **at most one** of `on` and `relationship`. If `on` is present it wins; if `relationship` is present
it names a catalog relationship; if both are absent `CqmBinder` uses the one unambiguous discovered or configured
relationship for the pair, and reports `cqm.relationshipAmbiguous` with the candidates otherwise. Both present is
rejected by the schema and by direct construction. Automatic joins are executable through the compiled engine.

## Temporal literals

The wire grammar is canonical, culture-independent and exact (TS2-02):

| Type | Accepted form |
| --- | --- |
| `date` | `yyyy-MM-dd` |
| `time` | `HH:mm:ss` or `HH:mm:ss.FFFFFFF` (1–7 fractional digits) |
| `datetime` | `yyyy-MM-ddTHH:mm:ss` or `yyyy-MM-ddTHH:mm:ss.FFFFFFF` (no offset) |
| `datetimeOffset` | the `datetime` form plus a mandatory `Z` or `±HH:mm`, with optional 1–7 fractional digits |

Incomplete values, a present decimal separator with zero digits (`12:30:00.`), date-only datetimes, missing offsets,
offset-bearing `datetime` and more than seven fractional digits are rejected. No normalization or rounding is applied.

## Local QA closure (2026-11-02)

The post-fix QA (historical, in Git) confirmed automatic-join representation and the main temporal
corrections, and identified the dangling decimal separator (TS3-03). The local fix cycle closes it: every temporal
parser now requires at least one digit after a present separator. Exact-source remote CI was green on `f16f653`;
The 2026-11-04 independent QA (historical, in Git) and exact-source CI on `2f63e58` now accept
ADR 0016's bounded structural slice. The [delivery plan](./backlog.md) now tracks the host, OAuth, adapters and
release; binding, typing, normalization, join planning, compilation and execution are implemented library APIs.

The previous QA (historical, in Git) found TS2-01/TS2-02; both are fixed and regression-tested.
Structural success is not by itself catalog/type/operational validation: `CqmBinder`, `CqmTypeChecker`, `CqmQueryPlanner`
and the compiler reject disconnected or incompatible shapes, while timeouts and database-side budgets remain the
administrator's responsibility; `page` only bounds returned pagination, not source work.
