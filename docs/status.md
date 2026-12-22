# Status — thesqlodatamcp

Updated: **2026-12-22**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 6 — Hardening and v1 release: SQL-15 and SQL-16 implemented, SQL-17 pending |
| Last implemented work | SQL-16 (artifacts, Docker/Compose, sample, guides, strict configuration) on `claude/inspiring-cannon-x2874p`; code final `ce7e067` |
| Pending QA | None — checkpoint 5: round 1 `66265cd` (2 P1 fixed in `a9f5f6b`), round 2 `a9f5f6b` no P0/P1, first-start race fixed in `ce7e067` |
| Next steps | SQL-17 (release candidate, client/security matrix, release notes, §29 crosswalk); the owner authorizes tag and release |
| Owner decision needed | Accept ADR 0028 by merging the delivery; choose the second desktop MCP client (ADR 0017 item 3) |
| Authorized work | Milestone 6 (SQL-15…17) — SQL-15 and SQL-16 complete |
| `main` on GitHub | `84551e5` — PR #12 (Milestone 5) merge |
| Previous delivery | PR #12 merged; required CI is manual-only (D-03), not run |
| Open PRs | None for Milestone 6 yet; Dependabot alerts are disabled, no Dependabot PRs to review |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build | warning-free, 0 errors, NuGet audit on, no vulnerable packages | `ce7e067` |
| Non-SQL tests | 1,044 pass (Core 292, Integration 496, Persistence 82, SqlServer 173, Protocol 1) | `ce7e067` |
| Formatter, Markdown links, supply chain, third-party notices | pass | `ce7e067` |
| Fixture-static | 3 pass | `ce7e067` |
| Real SQL Server (local SQL Server 2025, serialized) | 24 pass (adds the sample deployment under the least-privilege login) | `ce7e067` |
| Linux artifact smoke (`eng/smoke-artifact.sh`, real SQL) | pass, 114 checks: install, restart, upgrade, restore, key loss, online-backup restore, oversize bodies on real Kestrel | `ce7e067` |
| Artifacts | linux-x64 `.tar.gz` and win-x64 `.zip` rebuilt twice with identical SHA-256 | `a9f5f6b` |
| Mutation probes | round 2: 10 of 12 killed; the 2 survivors (body cap on TestServer) are deferred and covered by the smoke | `a9f5f6b` |
| GitHub Actions | manual-only (D-03); local gates are the oracle | — |

## Steps

| Step | State |
| --- | --- |
| Milestones 0–3, CQM, query engine, host, JSON API | DONE |
| SQL-09…11 (security state, OAuth, backoffice) | DONE — UAT pending (merged, PR #11) |
| SQL-12…13 (OData, MCP) | DONE — UAT pending (merged, PR #12) |
| SQL-14 (equivalence, least privilege) | DONE |
| SQL-15 (hardening) | DONE — UAT pending (ADR 0028, [security.md](security.md)) |
| SQL-16 (packaging, guides) | DONE — UAT pending (artifacts, Compose, sample, [guides](guides/README.md)) |
| SQL-17 (release candidate) | PLANNED |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| S15-OPS, S15-TEST | P3 | SQL-17 | Operational P3s and test-strength gaps from SQL-15 QA, re-deferred (backlog `Carried over`); REC-10 key-file permission log. |
| S16-BODY | P2 | SQL-17 / UAT | The MCP/JSON read-time body cap is not provable under TestServer (mutants survive); the smoke proves it on real Kestrel; a real-Kestrel test is open. |
| S16-CFG, S16-PKG, S16-NOTICES | P3 | SQL-17 | Scalar-key typos, short-name near-miss rule, config reload on a bad edit; floating `sdk:10.0` tag, cross-asset consistency tests; notices not wired to a gate and under legal review. |
| M4/M5 P2/P3 remainders | P2/P3 | post-v1 | Re-deferred with reasons in the backlog `Carried over`; reopen on evidence. |

M5 items OD-SEC-01, T2-06, T2-10, M4 AUTH-2/AUTH-R2-01/AUTH-R3-01, TS-05/10, Q2c-03, QA8-04 and M6 Q3-07, Q3-13, SC-07 are closed.
Details in [qa-status.md](qa-status.md).

## Pending UAT (owner)

Milestone 4, 5 and 6 checklists in [backlog.md](backlog.md). Milestone 6 so far: build and run the Docker image and the Compose
sample profile (no Docker daemon was available), run the Windows archive and register the service wrapper, a version-to-version
upgrade, restore on a real second host with and without the key file, read-only and full-volume rehearsals on a real volume,
second-instance refusal, a Debug-level log review with real traffic, the supply-chain script on your build host, the legal review
of `THIRD-PARTY-NOTICES.md` (including the Identity.Client NativeInterop licence). Milestone 5: second desktop MCP client, MCP
Inspector, a real OData client, real OAuth tokens per resource over HTTPS, a read-only production SQL login. Milestone 4: real
OAuth client, `/admin` in a real browser, restart and backup/restore.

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
  is available here: the image, the Compose sample profile and the Windows archive are built or validated statically only.
- The artifact smoke upgrades from the same version; a version-to-version upgrade needs a second release (owner UAT).
- `page` bounds returned rows, not source scan cost; timeouts and database-side budgets still apply.
