# ADR 0026 — OData v1 read-only profile

- **Status:** Accepted for implementation (2026-12-22, SQL-12). The owner confirms by merging the delivery PR.
- **Date:** 2026-12-22

## Context

SQL-12 adds the OData adapter of handoff §13. [ADR 0003](0003-protocol-identity-catalog-libraries.md) chose
`Microsoft.AspNetCore.OData` 9.5.0 and warned that the spike's direct query handling must not become a query bypass.
The handoff fixes the v1 feature list but leaves open how entity sets are named, how OData types map to the CQM, what the
service does with keyless views and non-identifier names, how paging interacts with the row budget, and which requests
fail explicitly.

## Decision

### Library use, no bypass

- The adapter uses the OData libraries (`Microsoft.OData.Edm`, `Microsoft.OData.Core`, pulled in by the pinned package)
  for exactly three things: the runtime EDM, XML CSDL writing and **URI parsing**. It does **not** use ASP.NET Core OData
  routing, controllers, `ODataQueryOptions` or its LINQ query translation. Requests are handled by one authorized minimal-API
  endpoint under `/odata`, parsed by `ODataUriParser` against the EDM, translated into a `CqmQuery` and executed by the
  shared `IQueryEngine`. There is no other path to the source.
- The EDM is built only from the `CatalogReadView` of the active `ICatalogSnapshot` (TS-01), cached per snapshot. Hidden
  entities and their fields never exist in it.

### Entity sets

- An entity set exists for every exposed **table or view that has a logical key** (overlay `odata.key` or the physical
  primary key). Keyless views stay available through MCP and JSON only (handoff §8.5); no key is synthesized.
- `odata.enabled: false` excludes an entity. A key field that is nullable, binary, double or JSON excludes the entity
  (an EDM key must be a non-null, comparable primitive). Fields of canonical type `unknown` are omitted from the type.
  Every exclusion is recorded as a stable reason (`odata.noKey`, `odata.disabled`, `odata.keyNullable`,
  `odata.keyUnsupportedType`, `odata.nameInvalid`, `odata.nameDuplicate`, `odata.typeUnsupported`, `odata.noProperties`)
  on the model; hidden entities are not even listed.
- **Names are deterministic and stable across revisions.** The set name is the overlay `odata.entitySetName` when one is
  configured, otherwise `schema.object` with every character outside letters, digits and `_` replaced by `_` (so
  `sales.Orders` is `sales_Orders`; a collision between two generated names gets an ordinal suffix). A configured name that is
  not a valid EDM identifier or repeats another set's name is an owner mistake and excludes that entity with
  `odata.nameInvalid` / `odata.nameDuplicate`, rather than silently renaming it. The type is `<Set>Type` in namespace
  `Gateway`, container `Container`. A property is the physical column name when it is a valid identifier, otherwise sanitized the same way
  (leading digit gets `_`); a collision gets `_<ordinal>`. Identifiers never depend on other entities appearing or
  disappearing, so client bookmarks and Power BI queries survive a refresh.

### Type mapping

| CQM | EDM | JSON |
| --- | --- | --- |
| boolean, int16/32/64, double | `Edm.Boolean`, `Int16/32/64`, `Double` | JSON values (int64 and decimal are numbers) |
| decimal | `Edm.Decimal` (precision/scale facets when known, else variable scale) | number |
| string, json | `Edm.String` | string (json is the JSON text) |
| guid | `Edm.Guid` | lowercase `D` string |
| date | `Edm.Date` | `yyyy-MM-dd` |
| time | `Edm.TimeOfDay` | `HH:mm:ss[.fffffff]` |
| datetimeOffset | `Edm.DateTimeOffset` | `…±HH:mm` / `Z` |
| datetime (no offset) | `Edm.DateTimeOffset` | **UTC with `Z`** |
| binary | `Edm.Binary` | base64url |

OData has no zone-less timestamp. A SQL `datetime`/`datetime2` is published as an instant in UTC and a filter literal
compared with such a field is converted to UTC and used as a local datetime. This is a documented limitation: sources
that store local times are displayed with a `Z` they do not carry.

### Requests

- Path forms: service document (`/odata`), `$metadata`, `Set`, `Set(key)` (simple or composite, parentheses syntax) and
  `Set/$count`. Anything else is 404 (unknown/hidden/skipped set) or 501 (valid OData outside the profile).
- Query options: `$select`, `$filter`, `$orderby`, `$top`, `$skip`, `$count`, `$format=json`. `$select` accepts structural
  properties and `*`; `Set(key)` accepts `$select` only; `Set/$count` accepts `$filter` only. Duplicated system options,
  unknown `$` options and a request target over 8,192 bytes are refused (400/414); `$expand`, `$search`, `$apply`,
  `$compute`, `$levels`, `$skiptoken`, `$id`, `$deltatoken` and unknown functions are **501** with a stable code. Custom
  query parameters are passed to the parser unchanged; an `@alias` used in `$filter`/`$orderby` is refused with 501
  (`odata.unsupportedFilter`). `concat` follows SQL `CONCAT` (NULL as empty string), as the shared CQM compiler does.
- `$filter` supports `eq ne gt ge lt le and or not`, `in`, `add sub mul div mod`, unary minus, `null` comparison,
  `contains startswith endswith length tolower toupper trim concat substring year month day round floor ceiling`.
  A bare Boolean property or literal used as a condition (`$filter=Active`, `not Active`, `Active and …`) is spelled
  `x eq true`, because T-SQL does not accept a bit column as a predicate. Chains of the same `and`/`or` are one n-ary
  application. `ne`, `not` and comparisons follow SQL three-valued logic: a row whose operand is NULL is not returned by
  `x ne 5` or `not (x eq 5)`, unlike OData's null-as-value reading, and this is identical over JSON, MCP and OData
  (use `x eq null`/`x ne null` to test for NULL). `length` ignores trailing spaces (SQL `LEN`).
  `substring` is rebased from OData's zero-based index to the CQM's one-based start. Operand types are checked by the CQM
  type checker, not by OData promotion: where OData promotes a `Date` to a `DateTimeOffset` the query is rejected with a
  CQM type error (400).
- Every response is read-only: any method other than `GET` is 405 with `Allow: GET`.
- Responses are `application/json;odata.metadata=minimal`; `odata.metadata=full`, XML data and OData versions below 4.0
  are 406. `$metadata` is `application/xml` (CSDL 4.0). `Cache-Control: no-store`, `OData-Version: 4.0`.

### Paging and the row budget

- Server-driven paging with `OData:PageSize` (default 1,000, at most `Query:MaxPageSize − 1` and `Query:MaxRows − 1`). The
  adapter reads one extra row to know whether a next page exists; `@odata.nextLink` is absolute on `Hosting:PublicBaseUrl`
  (or the request origin) and carries the original query with `$skip` advanced and `$top` reduced to what is left.
  `$top` that fits in one page never produces a link. The link uses `$skip`, so there is no server-held token.
- The query the adapter builds is round-tripped through the CQM serializer and strict parser before it runs, so OData obeys
  exactly the structural budgets of the JSON contract (arguments per operator, ordering keys, select width, expression depth).
- The key is appended to the order as a tie-breaker, so every page of a read is deterministic.
- Paging is offset based and shares the CQM budget: `offset + limit` cannot exceed `Query:MaxRows` (default 10,000), where
  `limit` includes the one probe row, so with the default page size the last reachable page ends one row before the budget. A
  client that pages beyond it gets a 400 `cqm.limitExceeded` instead of silently truncated data. Raise `Query:MaxRows`
  for larger tables; keyset paging is a v3 candidate.

### Errors

OData JSON errors (`{"error":{"code","message","target","details"}}`) with the engine's stable codes in `details`; CQM
validation failures are 400 (the JSON API's 422 becomes 400 here), source failures 503/504 with `Retry-After`. Messages come
from the library or the engine and never contain SQL, connection strings or literal values.

## Consequences

- `Microsoft.AspNetCore.OData` stays referenced but its MVC integration is unused; a later step may replace it with direct
  `Microsoft.OData.Core`/`Edm` references.
- `docs/odata.md` publishes the capability matrix every release (handoff §13).
- Navigation properties, `$expand`, `any/all`, `$apply`, `$batch` and richer functions are v2/v3 and fail with 501 today.
- A SQL `real`/`float` key is excluded; `decimal` keys are allowed.
