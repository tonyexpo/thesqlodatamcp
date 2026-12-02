# ADR 0018 — Catalog exposure, diagnostics, and the public guide

- **Status:** Accepted (2026-12-02, after Q1 and the Q1-01 fix)
- **Date:** 2026-12-02

## Context

SQL-01a, SQL-01b, and SQL-01d close the rest of Checkpoint B. The v1 support matrix (ADR 0017) makes
`IncludedSchemas` mandatory and defines `publicGuide` as the only catalog narrative returned to data clients.
ADR 0006 fixed the technical-catalog representation and requires a compatibility review for canonical changes;
ADR 0009's projection currently throws when a foreign key targets an undiscovered object.

## Decision

- `SqlServerCatalogIntrospectionOptions` is the startup validation point: at least one included schema, no
  duplicates (case-insensitive), bounded counts, well-formed `schema.object` exclusions, and a positive timeout.
  Discovery applies the schema/exclusion predicate in SQL for columns, keys/indexes, and foreign-key sources. No
  caller text becomes a SQL identifier; only `@includedSchemaN`/`@excludedSchemaN`/`@excludedObjectN` parameters do.
- `TechnicalCatalog` gains an optional, deterministically ordered `Warnings` list (`code`, `subject`, `message`).
  The canonical JSON writes `warnings` only when non-empty, so a catalog with no warnings keeps its previous JSON
  and structural hash. Warnings participate in the hash when present.
- Foreign keys whose target is outside the exposed catalog are omitted with a `catalog.foreignKeyTargetExcluded`
  warning instead of failing the whole refresh (replacing ADR 0009's fail-closed behaviour for that case; structural
  inconsistencies and missing target fields still fail with an error naming the object/column).
- Graph node/edge tables, memory-optimized tables, and external tables are omitted with a named warning. Ledger
  `generated_always_type` 5–8 columns are omitted with a per-column warning; an entity left with no exposed column
  is omitted with a warning. Unsupported metadata that is not one of these cases fails with an error naming
  `schema.object[.column]`, and type-mapper failures are wrapped the same way.
- The semantic overlay accepts an optional `publicGuide` Markdown string. It is carried through `SemanticOverlay`,
  `MergedCatalog`, its canonical JSON/hash, and `CatalogReadView.PublicGuide`. `CatalogReadView` still strips the
  internal Markdown, name/title/description, and warnings; hidden-object names in `publicGuide` are the
  administrator's responsibility (documented in the backlog acceptance).

## Consequences

- A refresh with an excluded target no longer fails: the catalog is usable and the omission is visible as a warning.
- Existing catalogs without warnings or a public guide keep their canonical JSON and hashes; catalogs with either
  change are intentionally distinguishable.
- The provider-specific skip rules are conservative: unsupported objects stay out of v1 rather than being
  approximated. Real SQL integration covers schema/exclusion filtering and cross-boundary FK warnings; graph and
  ledger projection is covered by deterministic projection tests until a fixture object is added.
- No host or protocol adapter consumes `PublicGuide` yet; wiring it into `get_reporting_guide` remains SQL-13.

## Acceptance evidence

Local: warning-free solution build; non-SQL suites pass (Core, SQL Server, Persistence, Integration, Protocol);
real SQL Server 2025 on `sql1` passes the four integration tests, including `sales`-only discovery and
`ExcludedObjects`; integration teardown drops `TheSqlODataMcp_TestCatalog`. Independent Q1 review is required
before this ADR moves to Accepted.
