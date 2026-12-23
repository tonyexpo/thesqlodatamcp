# Release notes — v1.0.0-rc.1 (release candidate)

First release candidate of the v1 gateway. It is **not a final release**: the owner decides the tag and the release after
reading the open points at the end of this page. Capabilities and limits are in [capabilities.md](capabilities.md); the
evidence behind each claim is in `docs/release-candidate.md`.

Links to decisions, the backlog, status and QA pages resolve in the source repository; an archive ships only the guides, the
security model, the OData profile, the CQM document, the capability reference and this page.

## What it is

A self-hosted, read-only data gateway in front of one SQL Server source. AI assistants (MCP over Streamable HTTP), OData
clients (a read-only OData 4.01 profile) and plain HTTP clients (a versioned JSON query API, `POST` or `QUERY`) all run the
same typed query model; the SQL Server provider emits exactly one parameterized `SELECT` per operation using identifiers
that come only from the catalog. Callers never send SQL.

## What is in v1

| Area | Delivered |
| --- | --- |
| Query | Entity queries, joins by relationship, grouping and aggregates, calculated columns, paging; input limits enforced before parsing |
| Adapters | MCP (7 tools, stateless), OData v1 (`$select`, `$filter`, `$orderby`, `$top`, `$skip`, `$count`, paging links), JSON API (`/api/v1`) |
| Catalog | Introspection of the configured schemas, optional Markdown/YAML overlay (hide, alias, key, describe), public guide for AI clients, activation, refresh and upload through the backoffice |
| Security | Standalone OAuth server (dynamic client registration, authorization code with PKCE, refresh rotation), approval tokens, revocation, protected `/admin` backoffice, hardened headers, log floor, threat model in [security.md](security.md) |
| Operations | Persistent SQLite control store with encrypted state and a key file, readiness reasons, bounded query admission, backup and restore, versioned migrations |
| Packaging | Self-contained Linux x64 `.tar.gz` and Windows x64 `.zip`, Docker image, Compose profiles with a sample database, operator guides, `THIRD-PARTY-NOTICES.md` |

## Changes after the first RC build

An independent post-release-candidate QA round found one P1 and three P2 defects; they are fixed in the post-RC branch
(PR #21, code candidate `2a52fc2`; fix-candidate QA PASS_WITH_MINORS with no P0/P1) after the initial frozen candidate build:

- Unknown-typed catalog columns (`xml`, `sql_variant`, `hierarchyid`, spatial, unmapped) are rejected with
  `422 cqm.typeUnknown` in every query position instead of being read outside the bounded byte budget.
- OData empty, missing or blank system query options (`$filter=`, `$select=`, `$orderby=`, bare `$count`) answer
  `400 odata.invalidQueryOption` instead of being silently ignored.
- Startup refuses `Query:MaxPageSize` above 5,000, `Query:MaxJoins` above 8, `Query:MaxGroupByFields` above 12 and
  `Query:MaxExpressionDepth` above 31 (the reachable bound under the fixed 64-level JSON guard); `OData:PageSize` stays
  below `min(Query:MaxPageSize, Query:MaxRows)`.
- OAuth dynamic registration refuses non-ASCII redirect URIs and startup refuses a non-ASCII `Hosting:PublicBaseUrl`
  (use punycode); consent and challenge headers always use an ASCII authority, so an IDN value cannot turn into a 500.
- The shipped guides and documents no longer link to repository-only files or instruct archive users to run scripts that
  are not in the archive; several stale post-merge pages and configuration/guide details were corrected.

The archives must be rebuilt at the tagged/merged commit so they include these fixes; the hashes of the initial RC build
must not be published without rebuilding at that commit.

## Verify what you downloaded

The archives are built deterministically; `SHA256SUMS` lists both. Verify with
`sha256sum -c --ignore-missing SHA256SUMS` (Linux) or compare the SHA-256 by hand (Windows). The release candidate record
with the current hashes is `docs/release-candidate.md` in the source repository.

## Upgrading

This is the first packaged release, so there is nothing to upgrade from. For later versions the control store is migrated
on start and a database written by a newer gateway is refused and left untouched; follow the [upgrade guide](guides/upgrade.md)
and take a backup first ([backup and restore](guides/backup-restore.md)).

## Known limits

- One instance, one SQL Server source, a local file system for the SQLite control store; a second instance is refused.
- The gateway does not enforce read-only at the database itself: provision a `db_datareader`-only login
  ([operations guide](guides/operations.md)).
- OData v1 has no navigation, `$expand`, `$batch`, property access, aliases or `$search`; every unsupported feature answers an
  explicit `501` ([odata.md](odata.md)).
- OAuth is the standalone server only (no OIDC, Entra ID or managed identity); a token for one gateway resource is accepted
  by every adapter of the same gateway.
- Rate limits use the connection address; configure trusted proxies when running behind a reverse proxy.
- SQL Server 2019 and 2022 are supported but only SQL Server 2025 is version-tested.

## Open points before a final release

| Point | Why it matters |
| --- | --- |
| Owner acceptance tests (UAT) | Real MCP and OData clients, a browser session in `/admin`, HTTPS and a reverse proxy, the Docker image and Compose sample, the Windows archive, a version-to-version upgrade and a restore on a second host remain owner checks, deferred until the end of development (D-04). The full list is in `docs/backlog.md` (Milestones 4, 5 and 6) |
| Licence review of third-party notices | `Microsoft.Identity.Client.NativeInterop` (pulled in by the SQL client) ships with a licence whose clause 3(e) can forbid redistribution; the owner decides with counsel whether the archives and the image may carry it. See [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) |
| Deferred findings | P2 and P3 items with reasons are listed in `docs/qa-status.md`; none blocks a required path |
| Tag and release | The owner authorizes them. Nothing was tagged, signed or published |
