# Status — thesqlodatamcp

Updated: **2026-12-02**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 2 — CQM and SQL Server query engine |
| Last implemented work | Phase A′ (SQL7-01…04, SQL-A5, SQL-A6a) and SQL-01c, independently reviewed by QA0 |
| Pending QA | None — QA0 PASS_WITH_MINORS on `d51c117`; QA8-01…05 deferred (see [qa-status](qa-status.md)) |
| Next steps | S0 preparation (workflow, support-matrix ADR, SQL-gate isolation), then S1–S4: SQL-01a/01b, SQL-01d, SQL-02a–02d |
| Owner decision needed | None — SQL-00 defaults approved 2026-11-30; the ADR is recorded in S0 |
| Authorized work | S0–S4 (through Checkpoint C) after the QA0 PR merge; S5–S8 only after the Q1 merge |
| `main` on GitHub | `d51c117` — QA0 local gates verified |
| Open PRs | [#5](https://github.com/tonyexpo/thesqlodatamcp/pull/5) — QA0 report (docs-only) |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build | warning-free, 0 errors (local) | `d51c117` |
| Non-SQL tests | 380 pass (Core 243, Persistence 37, SqlServer 94, Integration 5, Protocol 1) | `d51c117` |
| Formatter, Markdown links | pass | `d51c117` |
| Fixture-static | 3 pass | `d51c117` |
| Real SQL Server (`sql1`, external mode) | 2 pass serialized; parallel run races on the fixed DB (QA8-01) | `d51c117` |
| GitHub Actions | automatic CI disabled (D-03): manual `workflow_dispatch` only, on owner request | — |

## Steps

| Step | State |
| --- | --- |
| Milestones 0 and 1 | DONE |
| CQM v1 structural slice (ADR 0016), Phase A (SQL-A1…A4) | DONE (independent QA 2026-11-04 and 2026-11-09) |
| Phase A′ (SQL7-01…04, SQL-A5, SQL-A6a), SQL-01c | DONE (QA0 `d51c117`, PASS_WITH_MINORS) |
| SQL-00 v1 support matrix | DECIDED — ADR recorded in S0 |
| SQL-01a | PLANNED — S1, with SQL-01b |
| SQL-01b | PLANNED — S1, with SQL-01a |
| SQL-01d | PLANNED — S2, closes Checkpoint B |
| SQL-02a…02d (checkpoint C) | PLANNED — S3–S4 |
| SQL-03…06 (query engine) | PLANNED — S5–S8, after the Q1 merge |
| SQL-07…17 (host, OAuth, adapters, release) | PLANNED — no host code before checkpoint C |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| TS-02 | P1 | SQL-01a | Schema/object filters must be applied SQL-side and validated at startup. |
| TS-06 | P1 | SQL-07 | Proxy trust list, empty admin token denial, MCP Origin policy. |
| TS-01 wiring | P1 | SQL-08/12/13 | Wire `CatalogReadView` into every public surface. |
| TS-05 | P2 | SQL-01b | Unusual metadata diagnostics. |
| REL-NAME, ADR-0014-LIM, DCR | P2 | SQL-04, SQL-07, SQL-10 | Design risks recorded in ADRs 0011, 0014, 0003. |
| TS-08/09/10 | P3 | SQL-15 | Triaged design/automation debt. |
| QA8-01 | P2 | S0/SQL-01a | External-server real-SQL tests race on the fixed test database. |
| QA8-02…05 | P2/P3 | SQL-01a | CQM serialize depth, deep-literal cost, stale ADR wording, boundary-test scope. Details in [qa-status.md](qa-status.md). |

The TS-* rows are planned gates for future steps, not regressions. QA8-01…05 are QA0 minors deferred to the next
step. Details in [qa-status.md](qa-status.md).

## Pending UAT (owner)

None.

## Known limits

- Milestone 2 is incomplete: no resolver, compiler, executor, host, OAuth or protocol adapters yet.
- The published CQM schema is a client contract; the server verdict is authoritative (some evaluators accept
  out-of-range `int64` literals that the server rejects).
- The local real-SQL gate needs the two integration classes serialized (or per-class databases) until QA8-01 is
  fixed; GitHub Actions is not available as a fallback for this range.
