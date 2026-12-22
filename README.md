# thesqlodatamcp

> A self-hosted, read-only data gateway for AI assistants, agents, OData clients, Power BI, and ordinary HTTP clients.

`thesqlodatamcp` is the definitive product and repository name. The imported architecture handoff uses “AI Data Gateway” as its original working title; [ADR 0001](./docs/decisions/0001-project-identity.md) records the subsequent naming decision.

The target product exposes relational reporting data through:

- MCP over Streamable HTTP;
- a documented read-only OData 4.01 profile;
- a versioned JSON query API;
- HTTP `QUERY`, with `POST` as the compatibility fallback.

All protocol adapters translate into one typed Canonical Query Model (CQM). Callers never submit SQL. The SQL Server provider resolves catalog identifiers, emits one parameterized `SELECT`, and executes with a least-privilege read-only database identity.

## Repository status

The gateway is feature-complete for v1 and in hardening and release preparation (Milestone 6): the .NET 10 host, SQLite
control store, standalone OAuth, protected backoffice, JSON API, read-only OData 4.01 profile and MCP Streamable HTTP
adapter all run on the one Canonical Query Model, against SQL Server. The current position, gates and open findings are in
[docs/status.md](./docs/status.md). This repository previously contained a legacy proof of concept; its final state is
preserved by the annotated tag `legacy-poc-final-2026-07-18` ([ADR 0001](./docs/decisions/0001-project-identity.md)).

## Product boundaries

- Read-only by construction; no writes or arbitrary commands.
- No caller-supplied or LLM-generated raw SQL.
- Runtime database introspection; no static ORM model for reporting data.
- EF Core is permitted only for the internal control store.
- One versioned CQM shared by MCP, OData, JSON, and future protocols.
- A small stable MCP tool surface, never one tool per table.
- Explicit capabilities and stable machine-readable validation errors.

The gateway is a catalog and query layer, not a BI dashboard builder, metric registry, report store, chart engine, or file-export service.

## Run it

| You want to | Start here |
| --- | --- |
| Install the gateway (Docker Compose, Linux archive, Windows archive) | [docs/guides/install.md](./docs/guides/install.md) |
| Try it with sample data | `deploy/sample/` (database script, catalog overlay, configuration) and the `sample` Compose profile |
| Connect an AI client or an OData/JSON client | [docs/guides/oauth-setup.md](./docs/guides/oauth-setup.md) |
| Describe your data for AI clients | [docs/guides/catalog-authoring.md](./docs/guides/catalog-authoring.md) |
| Operate, back up, upgrade, troubleshoot | [guides index](./docs/guides/README.md) |
| Build from source | `dotnet build thesqlodatamcp.slnx`, `dotnet run --project src/TheSqlODataMcp.Web` with the settings from the install guide |

Minimum settings: a read-only SQL Server login (`DataSource:ConnectionString`, `DataSource:IncludedSchemas`), a control-store
file (`ControlStore:ConnectionString`), the public URL (`Hosting:PublicBaseUrl`) and an admin token
(`Admin:BootstrapToken`); everything is validated at startup and an invalid configuration exits with code 78.

## Documentation

- [Authoritative project handoff](./docs/AI_DATA_GATEWAY_HANDOFF.md) — settled product boundaries, contracts, security model, release sequence, and v1 definition of done.
- [Operator guides](./docs/guides/README.md) — install, OAuth, catalog authoring, backup and restore, upgrade, operations, troubleshooting.
- [Security model](./docs/security.md) — threat model, recovery behaviour, logging policy, known limits.
- [Capabilities and limits](./docs/capabilities.md) and [release notes](./docs/release-notes.md) — what v1 does, its defaults and limits, and what is still open.
- [Release candidate record](./docs/release-candidate.md) and [client and security matrix](./docs/client-security-matrix.md) — the evidence behind each v1 claim and what only the owner can check.
- [Status](./docs/status.md) ([owner view](./docs/status.html)) — current position, gates, open findings and owner decisions.
- [Backlog](./docs/backlog.md) — milestones, SQL-00–17 steps with acceptance criteria and the handoff §29 crosswalk.
- [Decisions](./docs/decisions.md) — decision log indexing the [ADRs](./docs/decisions/0001-project-identity.md).
- [Canonical Query Model v1](./docs/cqm.md) and the [OData profile](./docs/odata.md) — the public query contracts.
- [Architecture](./docs/architecture.md) — concise architecture and legacy disposition.
- [QA status](./docs/qa-status.md) — latest adversarial QA per step and deferred findings.
- [Deterministic reporting-catalog fixture](./tests/fixtures/reporting-catalog/README.md) — portable logical contract plus SQL Server bootstrap and teardown assets.
- [Third-party notices](./THIRD-PARTY-NOTICES.md) and the [changelog](./docs/changelog.md).
- [Agent workflow](./AGENTS.md) — development process, gates and product boundaries for development chats.

License: [Apache License 2.0](./LICENSE).
