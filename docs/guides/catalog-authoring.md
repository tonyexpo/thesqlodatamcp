# Catalog authoring

The catalog is what AI clients and OData clients see. It is built from two layers:

1. **The technical catalog**, introspected from SQL Server: tables, views, columns, types, keys and foreign keys of the
   schemas you list. Identifiers come only from here, never from request text.
2. **The semantic overlay** (optional): administrator-written names, descriptions, aliases, relationships, OData keys and
   one public guide, in Markdown with YAML front matter. It describes; it can hide an object but never exposes one that is
   not in the technical catalog.

## Step 1 — decide what is exposed

| Setting | Meaning |
| --- | --- |
| `DataSource:IncludedSchemas` | **Required**, at least one. Only these schemas are discovered; there is no default schema. |
| `DataSource:ExcludedObjects` | `schema.object` entries removed from discovery (`sales.AuditLog`). |
| Overlay `exposed: false` | Hides an object that was discovered. |
| The SQL login | Defence in depth: grant `SELECT` on the exposed schemas only, so the database itself refuses everything else ([operations](operations.md#read-only-sql-login)). |

Not exposed in v1, whatever you list: graph node/edge tables, memory-optimized and external tables, ledger columns, and
foreign keys whose target is not exposed (shown as warnings in readiness and the backoffice).

## Step 2 — write the overlay

Use one Markdown file: YAML front matter between `---` lines, then free Markdown. The complete example is
`sample/catalog-overlay.md` in the archive (or `deploy/sample/catalog-overlay.md` in the source repository); the schema is
`src/TheSqlODataMcp.Core/Catalog/Schemas/semantic-overlay.v1.schema.json` in the source repository.

```markdown
---
catalogVersion: "1.0"          # required; must match the technical catalog version
name: Sales catalog            # internal, never sent to clients
description: Notes for administrators.
publicGuide: |                 # the ONLY narrative returned to clients (get_reporting_guide, /api/v1/catalog)
  Customers place orders; every order has lines for products. Amounts are in EUR.
entities:
  - source: sales.Customers    # required: schema.object, must exist in the technical catalog
    displayName: Customers
    description: One row per customer account.
    aliases: [clients, accounts]
    fields:
      CountryCode:
        displayName: Country
        description: ISO 3166-1 alpha-2 code.
    relationships:             # only for relationships the foreign keys do not already give you
      lastOrder:
        target: sales.Orders
        cardinality: one-to-many
        join: [{ sourceField: CustomerId, targetField: CustomerId }]
  - source: sales.OrderSummary # a view: OData needs a key you declare
    odata:
      enabled: true
      key: [OrderId]
  - source: sales.AuditLog
    exposed: false
---
# Administrator notes
Anything here is stored with the revision (the backoffice does not display it). It is data: never parsed, never put into a tool
description or server instructions.
```

Rules the importer enforces (strict, every problem reported at once with a stable code and a JSON pointer):

- Unknown keys are errors; YAML aliases and merge keys are refused; blank values are rejected.
- Every `source`, relationship `target`, join field and key must exist in the technical catalog.
- Limits: YAML 1,000,000 characters, 64 levels, 100,000 nodes; Markdown 2,000,000 characters.
- `catalogVersion` must equal the technical catalog's version, otherwise the merge fails with `merge.catalogVersionMismatch`.

Keep hidden object names out of `publicGuide`: the gateway cannot know they are secret.

## Step 3 — load it

| How | When |
| --- | --- |
| `Catalog:BootstrapMarkdownPath` (+ `Catalog:BootstrapYamlPath` if YAML is a separate file) | At start. `Catalog:BootstrapMode`: `ImportIfChanged` (default: import when there is no active revision or the technical or semantic catalog changed), `ImportIfEmpty` (only when none was ever activated), `AlwaysImport`, `Disabled` (never import at start; keep serving the active revision). See ADR 0014 (`docs/decisions/0014-catalog-activation-and-bootstrap-modes.md`). |
| `/admin` → *Catalog* → upload overlay | At run time: *Validate only* reports what would happen and stores nothing; *Validate and activate* stores a new revision and activates it. An uploaded overlay takes precedence over the bootstrap files at restart and on refresh (there is no action to clear it: activate an earlier revision to go back). |
| `/admin` → *Catalog* → *Refresh technical catalog* | Re-introspect the database after a schema change; the new revision is validated before it replaces the active one. |

A failed validation never replaces the active catalog. *Activate* on an older revision is the rollback; *Recover last valid
revision* serves the newest stored revision that is still valid when the active one is corrupt or missing (it reports
*nothing to recover* when the active revision is fine; to go back deliberately, activate an older revision); *Export* downloads the active catalog as JSON; *Prune* keeps the
newest 20 revisions plus the active and the last valid one.

## Step 4 — check what a client sees

```bash
curl -s -H "Authorization: Bearer $TOKEN" https://gateway.example.com/api/v1/catalog | python3 -m json.tool
curl -s -H "Authorization: Bearer $TOKEN" https://gateway.example.com/api/v1/catalog/entities/sales.Orders
```

Confirm: the entities you meant, none you excluded, the relationships and the `publicGuide` text. Names and descriptions
are what an AI client reads to choose fields, so write them for that reader (units, currencies, status meanings, which
view to prefer).

## When the schema changes

Dropping or renaming an object or column the catalog still lists makes queries fail with `execution.sourceSchemaChanged`
(`503`, no object names in the response). Refresh the catalog in `/admin`; update the overlay if it named the removed
object. Adding objects needs a refresh too: the catalog is a validated snapshot, not live metadata.
