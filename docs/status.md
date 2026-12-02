# Status — thesqlodatamcp

Updated: **2026-12-02**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 2 — CQM and SQL Server query engine |
| Last implemented work | S0–S4: SQL-01a/01b, SQL-01d, SQL-02a–02d on `dev/m2-01-04`; Q1 fixes applied |
| Pending QA | Q1b verification of the Q1 fixes (Q1 PASS_WITH_MINORS on `c8ca871`) |
| Next steps | Q1, then S5–S8 (SQL-03…06) after PR-A is merged |
| Owner decision needed | None — SQL-00 defaults recorded in ADR 0017 |
| Authorized work | S0–S4 implemented; S5–S8 only after the PR-A merge |
| `main` on GitHub | `4338e97` — QA0 merge |
| Open PRs | PR-A (S1–S4), to be opened after Q1 |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build | warning-free, 0 errors (local, candidate) | `dev/m2-01-04` |
| Non-SQL tests | 411 pass (Core 262, Persistence 37, SqlServer 106, Integration 5, Protocol 1) | candidate |
| Formatter, Markdown links | pass | candidate |
| Fixture-static | 3 pass | candidate |
| Real SQL Server (`sql1`, SQL Server 2025) | 4 pass, serialized collection | candidate |
| GitHub Actions | manual-only (D-03); local gates are the oracle | — |

## Steps

| Step | State |
| --- | --- |
| Milestones 0 and 1 | DONE |
| CQM v1 structural slice (ADR 0016), Phase A (SQL-A1…A4) | DONE (independent QA 2026-11-04 and 2026-11-09) |
| Phase A′ (SQL7-01…04, SQL-A5, SQL-A6a), SQL-01c | DONE (QA0 `d51c117`, PASS_WITH_MINORS) |
| SQL-00 v1 support matrix | DONE (ADR 0017) |
| SQL-01a, SQL-01b | IMPLEMENTED_PENDING_QA (S1) |
| SQL-01d | IMPLEMENTED_PENDING_QA (S2; closes Checkpoint B) |
| SQL-02a…02d | IMPLEMENTED_PENDING_QA (S3–S4; closes Checkpoint C) |
| SQL-03…06 (query engine) | PLANNED — S5–S8, after the PR-A merge |
| SQL-07…17 (host, OAuth, adapters, release) | PLANNED — no host code before checkpoint C |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| TS-02 | P1 | SQL-01a | Closed by the SQL-side exposure filters and startup validation (S1). |
| TS-06 | P1 | SQL-07 | Proxy trust list, empty admin token denial, MCP Origin policy. |
| TS-01 wiring | P1 | SQL-08/12/13 | Wire `CatalogReadView` into every public surface. |
| TS-05 | P2 | SQL-01b | Closed by named warnings/errors and skipped unknown metadata (S1). |
| REL-NAME, ADR-0014-LIM, DCR | P2 | SQL-04, SQL-07, SQL-10 | Design risks recorded in ADRs 0011, 0014, 0003. |
| TS-08/09/10 | P3 | SQL-15 | Triaged design/automation debt. |
| QA8-03 | P2 | SQL-07 | A host-configured `MaxJsonDepth` above the default exposes quadratic path strings; bound it at the host boundary. |
| QA8-04 | P3 | SQL-15 | ADR 0016's lock wording is stale; correct it during hardening. |

The TS-* rows are planned gates for future steps, not regressions. QA8-01/02/05 are closed; details in
[qa-status.md](qa-status.md).

## Pending UAT (owner)

None.

## Known limits

- Milestone 2 is incomplete: no resolver, compiler, executor, host, OAuth or protocol adapters yet.
- The published CQM schema is a client contract; the server verdict is authoritative (some evaluators accept
  out-of-range `int64` literals that the server rejects).
- The local real-SQL gate serializes the two integration classes (QA8-01 fixed); GitHub Actions is manual-only.
- The CQM is bound and limited but not executable: type inference, normalization, joins, compilation and execution
  remain S5–S8.
