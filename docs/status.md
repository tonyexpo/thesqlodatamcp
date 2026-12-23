# Status — thesqlodatamcp

Updated: **2026-12-23**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 6 — hardening and v1 release: PR #13 (SQL-15…17) merged as `fb26c1f`; post-RC QA fixes in PR #21; owner UAT and release decision pending |
| Last implemented work | Post-RC QA fixes WC-01 (P1) and WC-02/03/04 (P2) on `fix/post-rc-qa` (PR #21), code candidate `2a52fc2`; docs/guides realigned (WC-05); record in [release-candidate.md](release-candidate.md) and [changelog.md](changelog.md) |
| Pending QA | None — final delta QA on `963a6e2` returned PASS_WITH_MINORS (no P0/P1); P3 QA-R2-01…05 fixed in the final PR #21 commit; records in [qa-status.md](qa-status.md) |
| Next steps | Owner: review and merge PR #21; decide Dependabot #16; run the Milestone 4/5/6 UAT lists; decide the licence review; tag `v1.0.0-rc.1` at the final merged commit and rebuild both archives there, recording new hashes |
| Owner decision needed | Merge PR #21; Dependabot #16 (minor/patch group after baseline/notices update); tag and release `v1.0.0-rc.1`; licence review of `Microsoft.Identity.Client.NativeInterop`; choose the second desktop MCP client (ADR 0017 item 3) |
| Authorized work | Post-RC QA fixes (WC-01…WC-05) — complete in PR #21 |
| `main` on GitHub | `fb26c1f` — PR #13 (Milestone 6) merge, 2026-12-23 |
| Previous delivery | PR #13 merged (2026-12-23); required CI is manual-only (D-03), not run |
| Open PRs | [#21](https://github.com/tonyexpo/thesqlodatamcp/pull/21) (post-RC QA fixes and docs realignment, awaiting owner review/merge); Dependabot [#16](https://github.com/tonyexpo/thesqlodatamcp/pull/16) (minor/patch group; exact-version tests and notices need updating before merge). Dependabot majors #14, #15, #17, #18, #19, #20 closed with reasons. |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build (`dotnet build thesqlodatamcp.slnx --no-restore`, warnings are errors, NuGet audit on) | 0 warnings, 0 errors | `2a52fc2` |
| Non-SQL tests (`Category!=SqlServerIntegration`) | 1,092 pass, 0 fail, 0 skip (Core 293, Integration 543, Persistence 82, Protocol 1, SqlServer 173) | final PR #21 commit |
| Formatter, Markdown links, supply chain, third-party notices | pass (no vulnerable packages; xunit 2.9.3 legacy notice informational) | `2a52fc2` |
| Fixture-static | 3 pass | `2a52fc2` |
| Real SQL Server (local SQL Server 2025 17.0.5075.4, serialized `-m:1`) | 26 pass, 0 fail, 0 skip | `2a52fc2` |
| Post-RC QA | Fix candidate `366e203`: PASS_WITH_MINORS (no P0/P1; QA-R1-01/02 fixed in `2a52fc2`); final delta QA `963a6e2`: PASS_WITH_MINORS (no P0/P1; QA-R2-01…05 P3 fixed in final commit) | `366e203`, `963a6e2` |
| Artifacts `1.0.0-rc.1` and Linux smoke | Initial `aafee77` build/smoke (115 checks) is superseded by PR #21; rebuild and smoke at the final tagged commit after owner merge | `aafee77` (initial) |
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
| SQL-17 (release candidate) | DONE — UAT pending (merged in PR #13 `fb26c1f`; [release-candidate.md](release-candidate.md), [capabilities.md](capabilities.md), [release-notes.md](release-notes.md)) |
| Post-RC QA fixes (PR #21) | FIXED WC-01…WC-05 and QA-R1/QA-R2 P3s in `366e203`…final commit; WC-06…WC-12 deferred post-v1; both QA rounds PASS_WITH_MINORS (no P0/P1); owner merge pending |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| S16-BODY | P2 | post-v1 / UAT | The MCP/JSON read-time body cap is not provable under TestServer; the smoke proves it on real Kestrel; a real-Kestrel test is open. |
| WC-06…WC-12 | P3 | post-v1 | Post-RC deferrals: OData unsupported-form status, parse error totals, MCP 413 cache header, corrupt-key readiness reason, RFC 8707 narrowing, flaky smoke 413 check, contended host-test timeouts; details in [qa-status.md](qa-status.md) and the backlog. |
| S17-*, S15-*, S16-* | P3 | post-v1 | Archive modes, registration store fault, shipped docs tests, operational/test-strength/config edge cases, floating SDK tag, notices gate, legal review; reopen on evidence. |
| M4/M5 P2/P3 remainders | P2/P3 | post-v1 | Re-deferred with reasons in the backlog `Carried over`; reopen on evidence. |

## Pending UAT (owner)

Milestone 4, 5 and 6 checklists in [backlog.md](backlog.md); §29 owner remainders in [release-candidate.md](release-candidate.md).
Milestone 6: Docker image and Compose sample profile (the cloud session had no Docker daemon; a local daemon exists on this VM,
but the run remains owner UAT), Windows archive and service wrapper, version-to-version upgrade, restore on a real second host
with and without the key file, read-only/full-volume rehearsals, second-instance refusal, Debug log review with real traffic,
supply-chain script on your build host, legal review of `THIRD-PARTY-NOTICES.md` (including `Microsoft.Identity.Client.NativeInterop`).
Milestone 5: second desktop MCP client, MCP Inspector, a real OData client, real OAuth tokens per resource over HTTPS, a
read-only production SQL login. Milestone 4: real OAuth client, `/admin` in a real browser, restart and backup/restore.

## Known limits

- JSON API, OData and MCP need an OAuth access token (`Hosting:PublicBaseUrl` set, approval token from `/admin`); only
  `/health/*` is anonymous; OData data route also requires `Features:OData`.
- OData v1 is read-only with keyed tables and overlay-keyed views only; no navigation, `$expand`, `$batch`, aliases or
  `$search` (`docs/odata.md`). MCP is stateless: tools only.
- The gateway does not enforce read-only at the database: the operator provisions a `db_datareader` login (SQL-14).
- V1 is single-instance on a local file system (SQLite); a second instance is refused. Disk-full appears as `503` on the
  writing request, not in readiness. Rate limits use the connection address (configure trusted proxies).
- Load bounds (admission, deadline, byte budget) are tested at the executor, not across all adapters at once; the backoffice
  has no raw SQL box, token listing or clear-overlay action.
- On this shared VM the ext4 root disk intermittently stalls; host tests were run with `TMPDIR=/dev/shm` and real-SQL tests on
  a local SQL Server 2025 container with tmpfs data (`17.0.5075.4`). Host timeouts under contention remain WC-12.
- The artifact smoke upgrades from the same version; version-to-version upgrade needs a second release (owner UAT). The final
  `1.0.0-rc.1` archives must be rebuilt at the tagged/merged commit; the initial `aafee77` hashes are superseded by PR #21.
- `page` bounds returned rows, not source scan cost; timeouts and database-side budgets still apply.
