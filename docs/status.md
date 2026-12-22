# Status — thesqlodatamcp

Updated: **2026-12-22**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 5 — OData and MCP adapters: implemented, awaiting owner merge and UAT |
| Last implemented work | SQL-12 (OData v1), SQL-13 (MCP Streamable HTTP), SQL-14 (equivalence and least-privilege proof) on `claude/inspiring-cannon-x2874p`; code final `a5afc5c` |
| Pending QA | None — checkpoint 3: round 1 `ea33f0c` found one P1 (fixed), round 2 on `a5afc5c` PASS_WITH_MINORS |
| Next steps | Owner merge of the Milestone 5 delivery, then Milestone 6 (SQL-15…17) once authorized |
| Owner decision needed | Choose the second desktop MCP client (ADR 0017 item 3; blocks SQL-13 acceptance only); accept ADRs 0026–0027 by merging |
| Authorized work | Milestone 5 (SQL-12…14) — complete; nothing else authorized |
| `main` on GitHub | `7adb422` — PR #11 (Milestone 4) merge |
| Open PRs | None opened for Milestone 5 (not requested); Dependabot alerts are disabled, no Dependabot PRs reviewed |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build | warning-free, 0 errors, NuGet audit on | `a5afc5c` |
| Non-SQL tests | 909 pass (Core 278, Integration 401, Persistence 77, SqlServer 152, Protocol 1) | `a5afc5c` |
| Formatter, Markdown links | pass | `a5afc5c` |
| Fixture-static | 3 pass | `a5afc5c` |
| Real SQL Server (local SQL Server 2025, serialized) | 18 pass (adds OData and the JSON/MCP/OData equivalence corpus with the read-only login) | `a5afc5c` |
| Flakiness probe (OData + MCP + OAuth tests, 3 runs) | 199/199 each | `a5afc5c` |
| Mutation probes | 18 of 18 killed | `a5afc5c` |
| GitHub Actions | manual-only (D-03); local gates are the oracle | — |

## Steps

| Step | State |
| --- | --- |
| Milestones 0 and 1 | DONE |
| CQM v1 structural slice (ADR 0016), Phase A, Phase A′ | DONE (QA0 PASS_WITH_MINORS) |
| SQL-00 v1 support matrix, SQL-01a/01b/01d/02a–02d | DONE (S1–S4) |
| SQL-03…06 (query engine) | DONE (S5–S8, Q2c PASS_WITH_MINORS) |
| SQL-07 (host and lifecycle), SQL-08 (JSON/HTTP slice) | DONE (ADR 0021, 0022) |
| SQL-09 (security state), SQL-10 (standalone OAuth), SQL-11 (protected backoffice) | DONE — UAT pending (ADR 0023–0025, merged in PR #11) |
| SQL-12 (OData v1) | DONE — UAT pending (ADR 0026) |
| SQL-13 (MCP Streamable HTTP) | DONE — UAT pending (ADR 0027) |
| SQL-14 (equivalence, least privilege) | DONE |
| SQL-15…17 (hardening, packaging, release) | PLANNED — not authorized |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| M5-P2 | P2 | SQL-15 | OData logs `execution.failed` as a rejection (OD-SEC-01); temporal `$filter` UTC conversion untested (T2-06); MCP relationships untested (T2-10). |
| M5-P3 | P3 | SQL-15 | OData semantics notes (concat NULL, `@alias` 501, name stability, CSDL Precision), MCP schema/handler drift, corpus breadth, test-strength gaps. |
| M4-AUTH | P2/P3 | SQL-15 | Login limiter is one bucket behind an untrusted proxy; cookie not HTTPS-enforced; failed logins can fill the audit; CSP lacks `form-action`. |
| M4-OPS, M4-CAT | P2/P3 | SQL-15 | Two-step token revocation, partial-failure semantics, dashboard count query, check-then-apply race, overlay marker on prune, no clear-overlay action. |
| M4-TEST | P3 | SQL-15 | Test-strength gaps; backoffice "browser tests" are HTTP-level (real browser is UAT). |
| Q3-07, Q3-13 | P3 | SQL-16 | Unknown top-level configuration sections; operator-facing startup error. |
| Q4c-06 | P3 | SQL-15 | Kestrel body test for undeclared-length bodies. |
| TS-08/09/10, QA8-04, Q2c-03 | P3 | SQL-15 | Triaged design/automation and engine-error debt. |

TS-01 wiring, Q3-06 and Q4c-12 are closed by Milestone 5. Details in [qa-status.md](qa-status.md).

## Pending UAT (owner)

Milestone 4 and 5 checklists in [backlog.md](backlog.md). Milestone 5: choose and run the second desktop MCP client, MCP
Inspector against `/mcp`, a real OData client (Excel or Power BI) against `/odata` compared with the JSON API, real OAuth
tokens per resource over HTTPS, and a read-only production SQL login. Milestone 4: real OAuth client, `/admin` in a real
browser, backoffice flows, restart and backup/restore.

## Known limits

- The JSON API, OData and MCP need an OAuth access token (`Hosting:PublicBaseUrl` set, approval token from the backoffice);
  without `PublicBaseUrl` they answer 401 and the OAuth endpoints are absent. Only `/health/*` is anonymous.
- OData v1 is read-only with keyed tables and overlay-keyed views only; no navigation, `$expand`, `$batch`, aliases or
  `$search`; paging depth is bounded by `Query:MaxRows`; comparisons follow SQL three-valued logic (see `docs/odata.md`).
- MCP is stateless: tools only, no resources or prompts; the gateway does not itself enforce read-only at the database,
  the operator provisions a `db_datareader` login (proved in SQL-14).
- The backoffice is enabled only with an admin bootstrap token; it has no raw SQL box, no token listing and no action
  to clear an uploaded overlay; its browser behaviour is covered by HTTP-level host tests only.
- The real-SQL oracle was a SQL Server 2025 instance installed in the cloud session (the VM `sql1` was not reachable).
- `page` bounds returned rows, not source scan cost; timeouts and database-side budgets still apply.
- V1 is single-instance because of SQLite; the host is the only bootstrap caller.
