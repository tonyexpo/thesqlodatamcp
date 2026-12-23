# OData v1 capability matrix

The gateway is a **read-only** data service; it does not claim complete OData. This page is the published capability
matrix for the v1 profile (ADR 0026, `docs/decisions/0026-odata-read-only-profile.md`). Anything marked *no* answers an explicit
error (501 with a stable `code`, or 405 for writes), never a partial or silently different result.

> Links to decisions, the backlog, status and QA pages resolve in the source repository, not in a release archive.

Enable it with `Features:OData=true`; every route requires an OAuth access token (resource `…/odata`).

## Service surface

| Capability | v1 | Notes |
| --- | --- | --- |
| Service document `/odata` | yes | JSON, lists entity sets |
| `$metadata` | yes | CSDL 4.0 XML, one entity type per set, keys declared |
| Entity sets for tables | yes | name `schema_Object` (sanitized) or the overlay `odata.entitySetName` |
| Entity sets for views | keyed only | a view needs an overlay `odata.key`; keyless views are MCP/JSON only |
| Hidden / disabled entities | absent | 404, indistinguishable from a missing set |
| Collection `GET Set` | yes | server-driven paging, deterministic key order |
| Entity by key `Set(1)`, `Set(A=1,B='x')` | yes | parentheses syntax; slash-key syntax no |
| `Set/$count` | yes | `text/plain`, honours `$filter` |
| Property value, `$value`, `$ref`, `$batch` | no | 501 on `GET`; any non-`GET` method is 405 first. `/odata/$entity` is not a route (404) |
| Navigation properties, `$expand` | no | v2; 501 |
| Writes (`POST`, `PUT`, `PATCH`, `DELETE`) | never | 405 `Allow: GET` |
| Actions, functions, singletons, enums, spatial | no | |

## Query options

| Option | v1 | Notes |
| --- | --- | --- |
| `$select` | yes | structural properties and `*` |
| `$filter` | yes | see below |
| `$orderby` | yes | any supported expression; the key is appended as tie-breaker |
| `$top`, `$skip` | yes | bounded by `Query:MaxRows` (offset + limit) |
| `$count=true` | yes | `@odata.count`, a separate controlled count query; `$count=false` is also valid |
| `$format=json` | data requests only | other formats 406; on the service document and `$metadata` it is 400 `odata.invalidQueryOption`; `odata.metadata=full` is accepted by `$format` but refused (406) in `Accept` |
| `$skiptoken` | no | links use `$skip`; 501 |
| `$search`, `$apply`, `$compute`, `$levels`, `$id`, `$deltatoken`, `$entity` | no | v3 candidates; 501 |
| Parameter aliases `@p` | no | 501 `odata.unsupportedFilter` (v2 candidate) |

A supported option with an empty, missing or blank value (`$filter=`, `$filter`, `$filter=%20`, `$select=`, `$orderby=`,
bare `$count`, `$top=`, `$skip=`) answers `400 odata.invalidQueryOption` with the option name; it is never ignored.

## `$filter`

| Group | Supported |
| --- | --- |
| Comparison | `eq ne gt ge lt le`, `x eq null`, `x ne null`, `in (…)` |
| Logical | `and or not` |
| Arithmetic | `add sub mul div mod`, unary `-` |
| String | `contains startswith endswith length tolower toupper trim concat substring` |
| Date | `year month day` |
| Number | `round floor ceiling` |
| Not supported | `indexof`, `hour/minute/second`, `now`, `date`, `time`, `cast`, `isof`, `any/all`, lambda, geo, `matchesPattern` — 501 `odata.unsupportedFilter`. `has` is always 400 `odata.invalidQueryOption`: the model has no enum types |

A bare Boolean property is a valid condition (`$filter=Active`, `not Active`). Comparisons follow SQL three-valued logic: a
NULL operand is neither equal nor unequal, so `x ne 5` and `not (x eq 5)` do not return rows where `x` is NULL; test NULL
explicitly with `x eq null` / `x ne null`. `length` ignores trailing spaces. `concat` is SQL `CONCAT`: a NULL argument counts as an empty string instead of making the result NULL (identical over JSON, MCP and OData). Long `and`/`or` chains are fine (up to 100 terms).

String matching (`contains`, `startswith`, `endswith`) follows the source column's collation and matches `%`, `_` and `[`
literally. Operand types follow the CQM type rules, not OData promotion (a `Date` column is not comparable to a
`DateTimeOffset` literal).

## Types

See the mapping table in the ADR. A zone-less SQL timestamp (`datetime`, `datetime2`, `smalldatetime`) is published as
`Edm.DateTimeOffset` in UTC (`Z`). `xml`, `sql_variant`, `hierarchyid` and other `unknown` columns are omitted.

## Limits

| Limit | Default | Setting |
| --- | --- | --- |
| Server page size | 1,000 rows | `OData:PageSize` (at most `min(Query:MaxPageSize, Query:MaxRows) - 1`) |
| Rows reachable by paging (offset + limit) | 10,000 | `Query:MaxRows` |
| Request target | 8,192 bytes | fixed |
| Result bytes per request | 10 MiB | `Query:MaxResultBytes` |

Paging beyond the row budget answers 400 `cqm.limitExceeded`: offset + page size + the one probe row cannot exceed
`Query:MaxRows`, so the last page that can be read ends one row before the budget; raise `Query:MaxRows` for larger tables.

## Interoperability evidence

| Client | State |
| --- | --- |
| Microsoft OData library reader (`ODataMessageReader`, `CsdlReader`) | automated: metadata, collection, entity, error, service document |
| Power BI / Excel | owner UAT item (Milestone 5) |
