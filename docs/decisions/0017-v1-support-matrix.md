# ADR 0017 — v1 support matrix

- **Status:** Accepted
- **Date:** 2026-12-02

## Context

SQL-00 is the last Milestone 2 planning item. It fixes which SQL Server versions, artifacts, MCP clients, default
exposure policy, and public guide the v1 release supports. The owner approved the recommended defaults on
2026-11-30; this ADR records them before implementation continues. The only local test instance is the VM `sql1`,
reached over the tailnet, running the pinned .NET SDK 10.0.110 and a real SQL Server.

## Decision

1. **Supported source versions.** SQL Server 2019, 2022, and 2025 are supported for the reporting source. The local
   test instance `sql1` runs SQL Server 2025 (17.0.5065.9, RTM-CU11) and is the real-provider gate for this
   milestone; the fixture's portable contract must remain valid on 2019 and 2022. Provider-specific behaviour that
   differs between versions is rejected explicitly rather than approximated.
2. **Artifacts and operating systems.** v1 ships Windows x64 and Linux x64 self-contained artifacts plus a Docker
   image and Docker Compose sample. The application targets .NET 10 and remains a normal ASP.NET Core host.
3. **MCP clients proven end to end.** MCP Inspector plus one real desktop MCP client chosen by the owner. The second
   client is an owner acceptance item before SQL-13 closes; it is recorded as pending UAT until then.
4. **Default exposure.** Every discovered user table/view is visible to authenticated callers unless excluded, but a
   non-empty `DataSource:IncludedSchemas` is mandatory at startup: there is no implicit `dbo` fallback. Empty or
   whitespace-only schema entries fail configuration validation, naming the key. SQL-01a implements the SQL-side
   filtering; excluded objects never reach the technical catalog, the control store, or logs.
5. **Public guide.** `get_reporting_guide` returns an administrator-written `publicGuide` overlay field (Markdown),
   or `configured: false` when absent. The catalog-level narrative, descriptions, and warnings remain internal and
   are never returned by that tool. SQL-01d implements the field, its canonical representation, and
   `CatalogReadView.PublicGuide`.

## Consequences

- SQL-01a and SQL-01d are unblocked; SQL-01b and the binder slices remain independent.
- The real-provider gate runs against SQL Server 2025 on `sql1`; a claim about 2019/2022 requires evidence from a
  matching instance, and until then those versions are supported-but-not-version-tested.
- The mandatory `IncludedSchemas` rule is a startup contract, not a convention: a host that leaves it empty must fail
  rather than silently expose `dbo`.
- The owner still owes the choice of the second desktop MCP client; it blocks SQL-13 acceptance, not Milestone 2.
- GitHub Actions is not part of this matrix; delivery verification is local per decisions D-02 and D-03.
