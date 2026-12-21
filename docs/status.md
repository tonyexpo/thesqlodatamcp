# Status — thesqlodatamcp

Updated: **2026-12-21**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 4 — OAuth and backoffice: implemented, awaiting owner merge and UAT |
| Last implemented work | SQL-09 (control-store security state), SQL-10 (standalone OAuth), SQL-11 (protected backoffice) on `claude/inspiring-cannon-x2874p`; code final `b3d191f` |
| Pending QA | None — checkpoint 1 (SQL-09/10, `f3a396c`) and checkpoint 2 (SQL-11, `b3d191f`) each PASS_WITH_MINORS after three rounds |
| Next steps | Owner merge of the Milestone 4 delivery, then Milestone 5 (SQL-12…14) once authorized |
| Owner decision needed | Choose the second desktop MCP client (ADR 0017 item 3; blocks SQL-13 acceptance only); accept ADRs 0022–0025 by merging |
| Authorized work | Milestone 4 (SQL-09…11) — complete; nothing else authorized |
| `main` on GitHub | `df28a74` — PR #10 (SQL-08) merge |
| Open PRs | None opened for Milestone 4 (not requested); Dependabot alerts are disabled, no Dependabot PRs reviewed |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build | warning-free, 0 errors, NuGet audit on | `b3d191f` |
| Non-SQL tests | 718 pass (Core 278, Integration 210, Persistence 77, SqlServer 152, Protocol 1) | `b3d191f` |
| Formatter, Markdown links | pass | `b3d191f` |
| Fixture-static | 3 pass | `b3d191f` |
| Real SQL Server (local SQL Server 2025, serialized) | 16 pass (compiler vocabulary, JSON API, source login/database failures) | `b3d191f` |
| Flakiness probe (backoffice + OAuth tests, 3 runs) | 98/98 each | `da19c3d` |
| GitHub Actions | manual-only (D-03); local gates are the oracle | — |

## Steps

| Step | State |
| --- | --- |
| Milestones 0 and 1 | DONE |
| CQM v1 structural slice (ADR 0016), Phase A, Phase A′ | DONE (QA0 PASS_WITH_MINORS) |
| SQL-00 v1 support matrix, SQL-01a/01b/01d/02a–02d | DONE (S1–S4) |
| SQL-03…06 (query engine) | DONE (S5–S8, Q2c PASS_WITH_MINORS) |
| SQL-07 (host and lifecycle) | DONE (Q3b PASS_WITH_MINORS, ADR 0021) |
| SQL-08 (JSON/HTTP slice) | DONE (Q4c PASS_WITH_MINORS, ADR 0022) |
| SQL-09 (security state) | DONE (ADR 0023) |
| SQL-10 (standalone OAuth) | DONE — UAT pending (ADR 0024) |
| SQL-11 (protected backoffice) | DONE — UAT pending (ADR 0025) |
| SQL-12…17 (OData, MCP, hardening, release) | PLANNED — not authorized |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| TS-01 wiring | P1 | SQL-12/13 | Closed for the JSON surface; wire the snapshot into OData and MCP. |
| M4-AUTH | P2/P3 | SQL-12/15 | Login limiter is one bucket behind an untrusted proxy; cookie not HTTPS-enforced; failed logins can fill the audit; CSP lacks `form-action`. |
| M4-OPS, M4-CAT | P2/P3 | SQL-15 | Two-step token revocation, partial-failure semantics, dashboard count query, check-then-apply race, overlay marker on prune, no clear-overlay action. |
| M4-TEST | P3 | SQL-15 | Test-strength gaps; backoffice "browser tests" are HTTP-level (real browser is UAT). |
| Q3-06 | P3 | SQL-13 | `McpOriginPolicy` is implemented and tested; wire it into the MCP endpoint. |
| Q3-07, Q3-13 | P3 | SQL-16 | Unknown top-level configuration sections; operator-facing startup error. |
| Q4c-06, Q4c-12 | P3 | SQL-15, SQL-12 | Kestrel body test; guard test so a new adapter cannot be anonymous. |
| TS-08/09/10, QA8-04, Q2c-03 | P3 | SQL-15 | Triaged design/automation and engine-error debt. |

REL-NAME, ADR-0014-LIM, DCR, Q3-03, Q3-09, Q3-10 and Q4c-01…05/07…11 are closed by Milestone 4. Details in
[qa-status.md](qa-status.md).

## Pending UAT (owner)

Milestone 4 checklist in [backlog.md](backlog.md): authorize a real OAuth client over HTTPS and call the API; exercise `/admin`
in a real browser (cookie, CSP, upload, 30-minute expiry); backoffice catalog and revocation flows; restart, file
permissions and backup/restore with the master key.

## Known limits

- The JSON API needs an OAuth access token (`Hosting:PublicBaseUrl` set, approval token from the backoffice); without
  `PublicBaseUrl` it answers 401 and the OAuth endpoints are absent. Only `/health/*` is anonymous.
- The backoffice is enabled only with an admin bootstrap token; it has no raw SQL box, no token listing and no action
  to clear an uploaded overlay.
- The real-SQL oracle was a SQL Server 2025 instance installed in the cloud session (the VM `sql1` was not reachable).
- Backoffice browser behaviour is covered by HTTP-level host tests only.
- The CQM is exposed over HTTP by the JSON API only; OData and MCP arrive in SQL-12/13.
- `page` bounds returned rows, not source scan cost; timeouts and database-side budgets still apply.
- V1 is single-instance because of SQLite; the host is the only bootstrap caller.
