# Status — thesqlodatamcp

Updated: **2026-12-21**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 3 — Host and JSON API |
| Last implemented work | SQL-08 (JSON/HTTP slice) plus the NU1903 pin and the SQL-05 compiler P1 fixes; candidate `83b12f4` on `claude/inspiring-cannon-x2874p`, pushed, no PR yet |
| Pending QA | None — Q4 FAIL and Q4b FAIL closed by Q4c PASS_WITH_MINORS on `83b12f4` (3 rounds used) |
| Next steps | SQL-09 only after an explicit owner authorization; its carried-over list starts with Q4c-01 |
| Owner decision needed | Review/merge the SQL-08 delivery (accepts ADR 0022); authorize SQL-09; choose the second desktop MCP client |
| Authorized work | SQL-08 range (complete); no further work authorized |
| `main` on GitHub | `8201e94` — PR #9 (docs sync) merge; the previous delivery PRs are merged |
| Open PRs | None (Dependabot alerts are disabled on the repository; no Dependabot PRs reviewed) |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build | warning-free, 0 errors, NuGet audit on (NU1903 closed) | `83b12f4` |
| Non-SQL tests | 531 pass (Core 276, Persistence 37, SqlServer 134, Integration 83, Protocol 1); 4 identical full runs in Q4c | `83b12f4` |
| Formatter, Markdown links | pass | `83b12f4` |
| Fixture-static | 3 pass | `83b12f4` |
| Real SQL Server (local SQL Server 2025, serialized) | 11 pass (compiler vocabulary + JSON API end to end) | `83b12f4` |
| GitHub Actions | manual-only (D-03); local gates are the oracle | — |

## Steps

| Step | State |
| --- | --- |
| Milestones 0 and 1 | DONE |
| CQM v1 structural slice (ADR 0016), Phase A, Phase A′ | DONE (QA0 PASS_WITH_MINORS) |
| SQL-00 v1 support matrix, SQL-01a/01b/01d/02a–02d | DONE (S1–S4) |
| SQL-03…06 (query engine) | DONE (S5–S8, Q2c PASS_WITH_MINORS) |
| SQL-07 (host and lifecycle) | DONE (Q3b PASS_WITH_MINORS, ADR 0021) |
| SQL-08 (JSON/HTTP slice) | DONE (Q4c PASS_WITH_MINORS, ADR 0022); denied to every caller until SQL-10 |
| SQL-09…17 (OAuth, backoffice, adapters, release) | PLANNED — not authorized |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| TS-01 wiring | P1 | SQL-12/13 | Closed for the JSON surface; wire the snapshot into OData and MCP. |
| Q4c-01 | P2 | SQL-09 | Alias fan-out in HAVING/ORDER BY re-compiles the select expression per reference: CPU/allocation amplification before admission. Must land before SQL-10 opens the API. |
| Q4c-02…05 | P2 | SQL-09 | Test the unmodified deny-by-default host; pin `MaxSqlLength` and the literal-conversion catch; real-SQL `dateTrunc` precision; execution failures logged as validation. |
| Q4c-06…12 | P3 | SQL-09/12/15 | Accept tie-break, 500-path headers, status-table tests, positive LIKE controls, comments, endpoint-enumeration guard, Kestrel body test. |
| REL-NAME, ADR-0014-LIM, DCR | P2 | SQL-09, SQL-11, SQL-10 | Relationship-name rule (re-targeted); revision retention; bounded DCR. |
| Q3-03 | P2 | SQL-11 | Permanent source errors retry as `source-unavailable`; classify with the source health test. |
| Q3-06 | P3 | SQL-13 | `McpOriginPolicy` is implemented and tested; wire it into the MCP endpoint. |
| Q3-07, Q3-13 | P3 | SQL-16 | Unknown top-level configuration sections; operator-facing startup error. |
| Q3-09 | P3 | SQL-09 | Restrict SQLite control-store file permissions before keys arrive. |
| Q3-10 | P3 | SQL-11 | A corrupt stored revision is not rebuilt automatically; recover through the admin refresh. |
| TS-08/09/10, QA8-04, Q2c-03 | P3 | SQL-15 | Triaged design/automation and engine-error debt. |

Q3-05 and the two SQL-05 compiler P1s are closed. TS-06 is FIXED in SQL-07 (forwarded-header allow-list, `PublicBaseUrl`/TLS, empty admin token, MCP origin
policy); QA8-03 is fixed because the host does not expose a configurable CQM depth. Details in
[qa-status.md](qa-status.md).

## Pending UAT (owner)

None.

## Known limits

- The JSON API is complete but denies every request (401) until SQL-09/10 provide authentication; only
  `/health/live` and `/health/ready` are anonymous.
- Compile cost of alias fan-out is not bounded by the SQL-text caps (Q4c-01); harmless while the API is denied.
- The real-SQL oracle for this delivery was a SQL Server 2025 instance installed in the cloud session (the VM `sql1`
  was not reachable); other gates are unchanged.
- Readiness reflects the last startup attempt; continuous source probing and admin-triggered refresh are SQL-11.
- The CQM is exposed over HTTP by the JSON API only; OData and MCP arrive in SQL-12/13.
- `page` bounds returned rows, not source scan cost; timeouts and database-side budgets still apply.
- V1 is single-instance because of SQLite; the host is the only bootstrap caller.
