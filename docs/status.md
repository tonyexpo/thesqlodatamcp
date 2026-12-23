# Status — thesqlodatamcp

Updated: **2026-12-22**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 6 — Hardening and v1 release: SQL-15, SQL-16 and SQL-17 implemented; owner UAT and the release decision pending |
| Last implemented work | SQL-17 (release candidate `1.0.0-rc.1`) on `claude/inspiring-cannon-x2874p`; frozen commit `aafee77`, record in [release-candidate.md](release-candidate.md) |
| Pending QA | None — SQL-17: round 1 `ff511c6` (no P0/P1; an audience-enforcement test gap fixed), round 2 `82a3a70` (no P0/P1; P3 wording fixed) |
| Next steps | Owner: merge the delivery, run the UAT lists, decide the licence review, tag and release |
| Owner decision needed | Tag and release `v1.0.0-rc.1`; licence review of `Microsoft.Identity.Client.NativeInterop`; choose the second desktop MCP client (ADR 0017 item 3) |
| Authorized work | Milestone 6 (SQL-15…17) — complete |
| `main` on GitHub | `84551e5` — PR #12 (Milestone 5) merge |
| Previous delivery | PR #12 merged; required CI is manual-only (D-03), not run |
| Open PRs | [#13](https://github.com/tonyexpo/thesqlodatamcp/pull/13) (Milestone 6, awaiting your merge); no Dependabot PRs to review |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build | warning-free, 0 errors, NuGet audit on, no vulnerable packages (clean clone) | `3ff2caa`, `aafee77` |
| Non-SQL tests | 1,055 pass (Core 292, Integration 507, Persistence 82, SqlServer 173, Protocol 1) | `3ff2caa` |
| Formatter, Markdown links, supply chain, third-party notices | pass | `aafee77` |
| Fixture-static | 3 pass | `3ff2caa` |
| Real SQL Server (local SQL Server 2025, serialized) | 25 pass | `3ff2caa` |
| Host-test flakiness probe (start-up, OAuth, recovery, key store, backoffice) | 168 pass, three runs | `3ff2caa` |
| Linux artifact smoke (`eng/smoke-artifact.sh`, real SQL) | pass, 115 checks | `aafee77` |
| Artifacts `1.0.0-rc.1` | linux-x64 and win-x64 archives built twice with identical SHA-256 (values in the RC record) | `aafee77` |
| Mutation probes | round 2: 4 of 4 killed (audience, OData refusals, YAML bootstrap) | `82a3a70` |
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
| SQL-17 (release candidate) | DONE — UAT pending ([release-candidate.md](release-candidate.md), [capabilities.md](capabilities.md), [release-notes.md](release-notes.md)) |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| S16-BODY | P2 | post-v1 / UAT | The MCP/JSON read-time body cap is not provable under TestServer; the smoke proves it on real Kestrel; a real-Kestrel test is open. |
| S17-* | P3 | post-v1 | Archive file modes follow the builder's umask, a registration store fault answers 400, shipped docs carry no test tying them to the code, startup message cosmetics; see the backlog `Carried over`. |
| S15-*, S16-* | P3 | post-v1 | Operational P3s, test-strength gaps, configuration edge cases, floating SDK image tag, notices gate, legal review; reopen on evidence. |
| M4/M5 P2/P3 remainders | P2/P3 | post-v1 | Re-deferred with reasons in the backlog `Carried over`; reopen on evidence. |

Details in [qa-status.md](qa-status.md).

## Pending UAT (owner)

Milestone 4, 5 and 6 checklists in [backlog.md](backlog.md); the §29 owner remainders are in [release-candidate.md](release-candidate.md). Milestone 6: build and run the Docker image and the Compose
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
