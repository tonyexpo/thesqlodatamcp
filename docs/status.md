# Status — thesqlodatamcp

Updated: **2026-12-22**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 6 — Hardening and v1 release: SQL-15 implemented, SQL-16 and SQL-17 pending |
| Last implemented work | SQL-15 (hardening, threat model, recovery, bounded load) on `claude/inspiring-cannon-x2874p`; code final `8cfccdb`, branch not yet pushed |
| Pending QA | None — checkpoint 4: round 1 `9a86868` and round 2 `5395602` PASS_WITH_MINORS, no P0/P1 |
| Next steps | SQL-16 (Docker/Compose, self-contained artifacts, guides), then SQL-17 (release candidate; the owner authorizes tag and release) |
| Owner decision needed | Accept ADR 0028 by merging the delivery; choose the second desktop MCP client (ADR 0017 item 3) |
| Authorized work | Milestone 6 (SQL-15…17) — SQL-15 complete |
| `main` on GitHub | `84551e5` — PR #12 (Milestone 5) merge |
| Previous delivery | PR #12 merged; required CI is manual-only (D-03), not run |
| Open PRs | None for Milestone 6 yet; Dependabot alerts are disabled, no Dependabot PRs to review |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build | warning-free, 0 errors, NuGet audit on, no vulnerable packages | `8cfccdb` |
| Non-SQL tests | 1,020 pass (Core 292, Integration 473, Persistence 81, SqlServer 173, Protocol 1) | `8cfccdb` |
| Formatter, Markdown links, supply chain | pass | `8cfccdb` |
| Fixture-static | 3 pass | `8cfccdb` |
| Real SQL Server (local SQL Server 2025, serialized) | 23 pass (adds byte budget, mid-stream cut, blocked-query deadline, burst, drift) | `8cfccdb` |
| Flakiness probe (host tests, 3 runs) | 206/206 each | `5395602` |
| Mutation probes | round 2: 17 of 22 killed; survivors recorded in qa-status | `5395602` |
| GitHub Actions | manual-only (D-03); local gates are the oracle | — |

## Steps

| Step | State |
| --- | --- |
| Milestones 0–3, CQM, query engine, host, JSON API | DONE |
| SQL-09…11 (security state, OAuth, backoffice) | DONE — UAT pending (merged, PR #11) |
| SQL-12…13 (OData, MCP) | DONE — UAT pending (merged, PR #12) |
| SQL-14 (equivalence, least privilege) | DONE |
| SQL-15 (hardening) | DONE — UAT pending (ADR 0028, [security.md](security.md)) |
| SQL-16 (packaging, guides) | PLANNED — authorized with Milestone 6, not started |
| SQL-17 (release candidate) | PLANNED |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| S15-OPS | P3 | SQL-16 | Operational P3s from SQL-15 QA (audit tail, 15-minute client reclaim, proxy-shared buckets, `execution.failed` as 422, REC-10, notices). |
| S15-TEST | P3 | SQL-16 / UAT | Surviving mutants and test-strength gaps; read-only volume and permission behaviour need a real volume (owner UAT). |
| Q3-07, Q3-13 | P3 | SQL-16 | Unknown top-level configuration sections; operator-facing startup error. |
| Q4c-06 | P3 | SQL-16 | Kestrel-socket test for undeclared-length bodies. |
| M4/M5 P2/P3 remainders | P2/P3 | post-v1 | Re-deferred with reasons in the backlog `Carried over`; reopen on evidence. |

M5 items OD-SEC-01, T2-06, T2-10 and M4 AUTH-2/AUTH-R2-01/AUTH-R3-01, TS-05/10, Q2c-03, QA8-04 are closed. Details in
[qa-status.md](qa-status.md).

## Pending UAT (owner)

Milestone 4, 5 and 6 checklists in [backlog.md](backlog.md). Milestone 6 so far: restore rehearsal with and without the key
file, read-only and full-volume rehearsal on a real volume, second-instance refusal and recovery, a Debug-level log review with
real traffic, and the supply-chain script on your build host. Milestone 5: second desktop MCP client, MCP Inspector, a real
OData client, real OAuth tokens per resource over HTTPS, a read-only production SQL login. Milestone 4: real OAuth client,
`/admin` in a real browser, restart and backup/restore.

## Known limits

- The JSON API, OData and MCP need an OAuth access token (`Hosting:PublicBaseUrl` set, approval token from the backoffice);
  only `/health/*` is anonymous.
- OData v1 is read-only with keyed tables and overlay-keyed views only; no navigation, `$expand`, `$batch`, aliases or
  `$search` (see `docs/odata.md`). MCP is stateless: tools only.
- The gateway does not itself enforce read-only at the database: the operator provisions a `db_datareader` login (SQL-14).
- V1 is single-instance on a local file system because of SQLite; a second instance is refused. Disk-full is visible as a
  `503` on the writing request, not in readiness. Rate limits use the connection address (configure trusted proxies).
- Load bounds (admission, deadline, byte budget) are tested at the executor, not across all adapters at once.
- The backoffice has no raw SQL box, token listing or clear-overlay action; its browser behaviour is covered by HTTP-level tests.
- The real-SQL oracle is a SQL Server 2025 instance installed in the cloud session (VM `sql1` unreachable). No Docker daemon
  is available here: container artifacts (SQL-16) cannot be verified in this environment.
- `page` bounds returned rows, not source scan cost; timeouts and database-side budgets still apply.
