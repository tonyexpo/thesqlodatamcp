# Status — thesqlodatamcp

Updated: **2026-12-02**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 3 — Host and JSON API |
| Last implemented work | SQL-07: host lifecycle, SQLite migration, bootstrap/readiness, TS-06 trust boundary (merged in `a5d693b`) |
| Pending QA | None — Q3 FAIL closed by Q3b PASS_WITH_MINORS on `91d628e` |
| Next steps | SQL-08 only after an explicit owner authorization; docs sync is docs-only |
| Owner decision needed | Authorize SQL-08 (JSON/HTTP slice) |
| Authorized work | No implementation work; SQL-08+ not authorized |
| `main` on GitHub | `a5d693b` — PR-C #8 (SQL-07) merge |
| Open PRs | None |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build | warning-free, 0 errors | `91d628e` |
| Non-SQL tests | 478 pass (Core 275, Persistence 37, SqlServer 115, Integration 50, Protocol 1); 10 consecutive full runs and 20 configuration-suite runs in Q3b | `91d628e` |
| Formatter, Markdown links | pass | `91d628e` |
| Fixture-static | 3 pass | `91d628e` |
| Real SQL Server (`sql1`, SQL Server 2025) | 7 pass, serialized collection | `91d628e` |
| GitHub Actions | manual-only (D-03); local gates are the oracle | — |

## Steps

| Step | State |
| --- | --- |
| Milestones 0 and 1 | DONE |
| CQM v1 structural slice (ADR 0016), Phase A, Phase A′ | DONE (QA0 PASS_WITH_MINORS) |
| SQL-00 v1 support matrix, SQL-01a/01b/01d/02a–02d | DONE (S1–S4) |
| SQL-03…06 (query engine) | DONE (S5–S8, Q2c PASS_WITH_MINORS) |
| SQL-07 (host and lifecycle) | DONE (Q3b PASS_WITH_MINORS, ADR 0021) |
| SQL-08 (JSON/HTTP slice) | PLANNED — not authorized |
| SQL-09…17 (OAuth, backoffice, adapters, release) | PLANNED |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| TS-01 wiring | P1 | SQL-08/12/13 | Wire `CatalogReadView` into every public surface. |
| Q3-05 | P2 | SQL-08 | `Query:MaxAggregates` is validated but the CQM has no aggregate cap yet; enforce before queries are exposed. |
| REL-NAME, ADR-0014-LIM, DCR | P2 | SQL-04, SQL-11, SQL-10 | Relationship-name rule; revision retention; bounded DCR. The host is now the single bootstrap caller. |
| Q3-03 | P2 | SQL-11 | Permanent source errors (login/permission) retry as `source-unavailable`; classify and surface them with the source health test. |
| Q3-06 | P3 | SQL-13 | `McpOriginPolicy` is implemented and tested; wire it into the MCP endpoint. |
| Q3-07, Q3-13 | P3 | SQL-16 | Unknown top-level configuration sections; operator-facing startup error instead of an unhandled options exception. |
| Q3-09 | P3 | SQL-09 | Restrict SQLite control-store file permissions before keys arrive. |
| Q3-10 | P3 | SQL-11 | A corrupt stored revision fails safely but is not rebuilt automatically; recover through the admin refresh. |
| TS-08/09/10, QA8-04, Q2c-03 | P3 | SQL-15 | Triaged design/automation and engine-error debt. |

TS-06 is FIXED in SQL-07 (forwarded-header allow-list, `PublicBaseUrl`/TLS, empty admin token, MCP origin
policy); QA8-03 is fixed because the host does not expose a configurable CQM depth. Details in
[qa-status.md](qa-status.md).

## Pending UAT (owner)

None.

## Known limits

- The host serves only `/health/live` and `/health/ready`; there is no authenticated data surface yet.
- Readiness reflects the last startup attempt; continuous source probing and admin-triggered refresh are SQL-11.
- The CQM is executable at library level; only SQL-08+ exposes it over HTTP or MCP.
- `page` bounds returned rows, not source scan cost; timeouts and database-side budgets still apply.
- V1 is single-instance because of SQLite; the host is the only bootstrap caller.
