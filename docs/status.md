# Status — thesqlodatamcp

Updated: **2026-12-23**. Source of truth for agents; [status.html](status.html) is the owner view of the same content.
Current state only; history is in [changelog.md](changelog.md).

## Current position

| Item | Value |
| --- | --- |
| Milestone | 6 — hardening and v1 release: PR #13 (SQL-15…17) merged as `fb26c1f`; post-RC QA fixes merged as PR #21 `8012cfc`; Dependabot #16 update merged (`f18f8e9` + `d37c1b8`); UAT deferred to the end of development (D-04) |
| Last implemented work | Post-RC QA fixes WC-01..WC-05 and QA-R1/R2 P3s merged in `8012cfc`; dependency minor/patch update (JsonSchema 7.4.0, Markdig 0.45.0, OData 9.7.1, EF 10.0.16, OpenIddict 7.10.1, MCP 1.4.2, xunit runner 3.1.5) with regenerated notices and baseline tests in `d37c1b8` |
| Pending QA | None — both adversarial rounds on PR #21 returned PASS_WITH_MINORS (no P0/P1; QA-R1/R2 fixed); dependency update verified by local gates |
| Next steps | Continue development as authorized; when development ends: run the Milestone 4/5/6 UAT lists (D-04), decide the licence review, then tag `v1.0.0-rc.1` at the final `main` commit and rebuild both archives there, recording new hashes |
| Owner decision needed | End-of-development UAT and licence review of `Microsoft.Identity.Client.NativeInterop`; tag/release timing; choose the second desktop MCP client (ADR 0017 item 3) |
| Authorized work | Post-RC QA fixes + Dependabot #16 — complete and merged; PR workflow replaced by direct merges (D-04) |
| `main` on GitHub | PR #21 merge `8012cfc`, Dependabot #16 merge `f18f8e9`, follow-up `d37c1b8`, plus this direct-to-main docs record commit |
| Previous delivery | PR #21 merged 2026-12-23 11:57 UTC (`8012cfc`); Dependabot #16 merged 2026-12-23 12:04 UTC (`f18f8e9`, follow-up `d37c1b8`); CI manual-only (D-03) |
| Open PRs | None. Dependabot #14, #15, #17, #18, #19, #20 closed with reasons; #16 merged. |

## Gates (last verified)

| Gate | Result | SHA |
| --- | --- | --- |
| Build (`dotnet build thesqlodatamcp.slnx --no-restore`, warnings are errors, NuGet audit on) | 0 warnings, 0 errors | `d37c1b8` |
| Non-SQL tests (`Category!=SqlServerIntegration`, serialized `-m:1`) | 1,092 pass, 0 fail, 0 skip (Core 293, Integration 543, Persistence 82, Protocol 1, SqlServer 173) | `d37c1b8` |
| Formatter, Markdown links, supply chain, third-party notices | pass (no vulnerable packages; xunit 2.9.3 legacy notice informational; notices regenerated for #16) | `d37c1b8` |
| Fixture-static | 3 pass | `d37c1b8` |
| Real SQL Server (local SQL Server 2025 17.0.5075.4, serialized `-m:1`) | 26 pass, 0 fail, 0 skip | `d37c1b8` |
| Post-RC QA | Post-RC QA on `fb26c1f`: FAIL (WC-01 P1, WC-02/03/04 P2, P3/docs); fix candidate `366e203`: PASS_WITH_MINORS; final delta QA `963a6e2`: PASS_WITH_MINORS (QA-R2 P3 fixed in `e907d29`); merged in `8012cfc` | `fb26c1f`, `963a6e2` |
| Artifacts `1.0.0-rc.1` and Linux smoke | Initial `aafee77` build/smoke (115 checks) is superseded; rebuild and smoke at the final tagged commit after development/UAT (D-04) | `aafee77` (initial) |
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
| Post-RC QA fixes (PR #21) | DONE — merged `8012cfc`; WC-01..WC-05 and QA-R1/R2 P3s fixed; WC-06..WC-12 deferred post-v1 |
| Dependabot #16 | DONE — merged `f18f8e9` + follow-up `d37c1b8`; baseline/notices/OData 8.x obsolete suppressions; gates green |

## Open findings

| ID | Severity | Target | Summary |
| --- | --- | --- | --- |
| S16-BODY | P2 | post-v1 / UAT | The MCP/JSON read-time body cap is not provable under TestServer; the smoke proves it on real Kestrel; a real-Kestrel test is open. |
| WC-06…WC-12 | P3 | post-v1 | Post-RC deferrals: OData unsupported-form status, parse error totals, MCP 413 cache header, corrupt-key readiness reason, RFC 8707 narrowing, flaky smoke 413 check, contended host-test timeouts; details in [qa-status.md](qa-status.md) and the backlog. |
| S17-*, S15-*, S16-* | P3 | post-v1 | Archive modes, registration store fault, shipped docs tests, operational/test-strength/config edge cases, floating SDK tag, notices gate, legal review; reopen on evidence. |
| M4/M5 P2/P3 remainders | P2/P3 | post-v1 | Re-deferred with reasons in the backlog `Carried over`; reopen on evidence. |

## Pending UAT (owner — deferred to the end of development, D-04)

Milestone 4, 5 and 6 checklists in [backlog.md](backlog.md); §29 owner remainders in [release-candidate.md](release-candidate.md).
Milestone 6: Docker image and Compose sample profile, Windows archive and service wrapper, version-to-version upgrade, restore on
a real second host with and without the key file, read-only/full-volume rehearsals, second-instance refusal, Debug log review with
real traffic, supply-chain script on your build host, legal review of `THIRD-PARTY-NOTICES.md` (including
`Microsoft.Identity.Client.NativeInterop`). Milestone 5: second desktop MCP client, MCP Inspector, a real OData client, real OAuth
tokens per resource over HTTPS, a read-only production SQL login. Milestone 4: real OAuth client, `/admin` in a real browser,
restart and backup/restore.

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
  `1.0.0-rc.1` archives must be rebuilt at the tagged commit; the initial `aafee77` hashes are superseded.
- `page` bounds returned rows, not source scan cost; timeouts and database-side budgets still apply.
