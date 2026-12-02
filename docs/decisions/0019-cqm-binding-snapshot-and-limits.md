# ADR 0019 — CQM binding, snapshot isolation, and query limits

- **Status:** Accepted (2026-12-02, after Q1 and the Q1-01 fix)
- **Date:** 2026-12-02

## Context

Checkpoint C requires the first executable boundary after the structural CQM contract: resolve the root and join
sources against the active catalog, bind every field reference and select alias, make unknown/hidden/ambiguous
names fail with stable paths, and enforce the page and width budgets a direct object graph can bypass. ADR 0016
deliberately left catalog resolution and limits out of the structural validator.

## Decision

- Add `ICatalogSnapshot` / `CatalogSnapshot`: one immutable `CatalogReadView` plus a non-negative revision id.
  `CqmBinder.Bind` captures the snapshot once and the resulting `BoundCqmQuery` exposes the same `RevisionId`
  and `MergedEntity` instances. A later activation cannot change an already-bound query.
- The binder is catalog-aware but provider-independent. It resolves `schema.object` strictly against
  `CatalogReadView.FindEntity`; a hidden entity and an absent one produce the same `cqm.entityNotFound` at
  `$.from.entity` or `$.joins[i].source.entity`.
- Field references must be `alias.field`, where the alias is a declared source and the field exists on the exposed
  entity (ordinal, case-sensitive). Failures use `cqm.fieldNotFound` with the exact expression path. Alias
  references in `having`/`orderBy` must name a select output. Structural rules stay in `CqmValidator`, which runs
  first; the binder only adds catalog and budget errors.
- Join resolution uses the merged relationship union: an explicit `on` wins and is not relationship-resolved; a
  named relationship must resolve to exactly one candidate from an earlier source; no name means the one
  unambiguous relationship, otherwise `cqm.relationshipNotFound`/`cqm.relationshipAmbiguous` lists candidates.
  Full equality/composite join validation remains SQL-04.
- `CqmQueryLimits` reuses `CqmLimits` for widths, depth, joins, group-by, ordering, and page size, and adds a
  `MaxRows` row budget. The binder enforces joins/select/groupBy/orderBy counts, expression depth, page limit,
  and offset+limit against the row budget with `cqm.limitExceeded` and the precise JSON path.
- Output columns are the select aliases in order; an empty `select` projects every root field in ordinal order.

## Consequences

- No source identifier is ever built from request text: only catalog identities found in the exposed view reach
  the bound model. Hidden metadata cannot leak through an entity error.
- The binder is the single place later slices (typing, normalization, joins, compiler) can consume instead of
  re-resolving names.
- `CqmLimits` remains the JSON-boundary guard; the binder re-checks the equivalent budgets for directly constructed
  queries, matching SQL-A6b's intent.
- Type inference, group-by completeness, join-condition typing, SQL compilation, and execution are still out of
  scope; this ADR only closes Checkpoint C.

## Acceptance evidence

Local: warning-free build; binder tests cover bind/select/default projection, hidden vs unknown, case-different
entity/field names, exact field paths, automatic/named/explicit joins, ambiguity and missing relationships, page and
row budgets, expression depth, and snapshot isolation; the full non-SQL suite and the four real SQL integration
tests pass on `sql1`. Q1 and the focused Q1b fix-verification round independently accepted this ADR on 2026-12-02.
