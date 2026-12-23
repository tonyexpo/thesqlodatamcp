# Release candidate record — v1.0.0-rc.1

The record of what the release candidate is, what ran against it and what only the owner can still judge. It describes
verified behaviour only. The owner decides the tag and the release; nothing was tagged, signed or published.

Related: [release notes](release-notes.md), [capabilities](capabilities.md), [client and security matrix](client-security-matrix.md),
[status](status.md), [QA status](qa-status.md).

## Identity

| Item | Value |
| --- | --- |
| Version | `1.0.0-rc.1` (archive names `thesqlodatamcp-1.0.0-rc.1-linux-x64.tar.gz` and `…-win-x64.zip`) |
| Initial frozen source commit | `aafee77d62a4747dbb5d04828fd36e6ee0d25445` on `claude/inspiring-cannon-x2874p` (Milestone 6 delivery, merged in PR #13 `fb26c1f`) |
| Post-RC QA fixes | PR #21 (`fix/post-rc-qa`) merged into `main` as `8012cfc6de05…` on 2026-12-23 11:57 UTC; initial fix candidate `366e203c21a762d457a1f29dc1c37c936d74ae43`, follow-up code candidate `2a52fc2ad570255eac23cf91e69a68c906b1c937`, final QA/docs commit `e907d293d7c93f7369d8505d9af2c3b80b12977d` |
| Dependency update | Dependabot #16 (minor/patch group) merged into `main` as `f18f8e93c7f721f53bf02df2c821dac81e460ec0` on 2026-12-23 12:04 UTC, followed by `d37c1b8` (exact-version baseline tests, regenerated `THIRD-PARTY-NOTICES.md`, OData 8.x Edm.Date/TimeOfDay obsolescence suppressions with ODL 9 migration notes): JsonSchema.Net 7.4.0, Markdig 0.45.0, AspNetCore.OData 9.7.1, EF Core 10.0.16, OpenIddict 7.10.1, MCP 1.4.2, Testcontainers.MsSql 4.17.0, xunit.runner.visualstudio 3.1.5 |
| Release commit | Not chosen yet: the owner will decide after further development and the end-of-development UAT (D-04); current `main` at `d37c1b8` plus the post-merge docs record |
| SDK and runtime | .NET SDK 10.0.116 for the initial cloud build; fix candidate verified locally with SDK 10.0.110 (`global.json` 10.0.110 `latestPatch`), self-contained runtime bundled in the archives |
| Initial Linux archive SHA-256 | `f863ec4cc61e504b61f812c27559a206996d7edcd250b0a5e2ea0f3f091450b4` (initial `aafee77` build only — **superseded, do not publish**) |
| Initial Windows archive SHA-256 | `727f6ee1be1a4bd505e6fba1dd18e787fbff9f0f5bcdfd3a0f992d48484152cd` (initial `aafee77` build only — **superseded, do not publish**) |
| Final archive SHA-256 | Pending: rebuild with `eng/publish-artifacts.sh 1.0.0-rc.1` from the final merged/tagged commit and record both hashes before publishing |
| Reproducibility | Initial `aafee77` archives were built twice with identical `SHA256SUMS`; the final rebuild must repeat that check at the release commit |
| Rebuild prerequisites | `eng/publish-artifacts.sh` needs `zip` for the Windows archive (not installed on this VM), NuGet cache or nuget.org access, and SDK 10.0.110+ (SDK 10.0.116 built the cloud initial archives, SDK 10.0.110 verified the fix candidate); run it on the owner build host at the final commit |

Only `docs/security.md`, `docs/odata.md`, `docs/cqm.md`, `docs/capabilities.md`, `docs/release-notes.md` and the guides are
shipped in the archives. The build embeds the source revision in the assemblies, so a rebuild at a different commit (a merge
commit, a tag) gives different bytes and different hashes. Independent post-RC QA found WC-01 (P1) and WC-02/03/04 (P2)
plus documentation findings; PR #21 fixes them with regression tests and touches application code, shipped docs and tests,
so the initial archives recorded above cannot be released. Publish only archives rebuilt from the final tagged commit and
record their new hashes here.

## Suites run on the initial frozen commit and the fix candidate

The initial full suites ran on `3ff2caadf28f5d1edaa78c775e3afc4ef9cac486`; the frozen commit `aafee77` differs from it only
in six Markdown files (no code, test or script); build, formatter, Markdown links, both archives and the Linux smoke were
rerun on the frozen commit, and the adversarial QA round 2 passed on `82a3a70`. That evidence belongs to the superseded
initial build. The post-RC fix candidate `366e203` passed a fresh adversarial QA round with **PASS_WITH_MINORS** (no P0/P1;
one residual P2 on plus-only OData option values and one P3 test-coverage gap, both fixed in `2a52fc2`). The final delta QA
on `963a6e2` also returned **PASS_WITH_MINORS** (no P0/P1; five P3 documentation/test findings fixed in `e907d29`). PR #21
merged as `8012cfc`; Dependabot #16 merged as `f18f8e9` + follow-up `d37c1b8`. Final gate counts are below and in
[status.md](status.md).

| Gate (initial `aafee77` build) | Result |
| --- | --- |
| Restore and build (`dotnet build thesqlodatamcp.slnx`, warnings are errors, NuGet audit on) | 0 warnings, 0 errors |
| Non-SQL tests | 1,055 pass, 0 fail, 0 skip (Core 292, Integration 507, Persistence 82, Protocol 1, SqlServer 173) |
| Real SQL Server (local SQL Server 2025, serialized, `-m:1`) | 25 pass, 0 fail, 0 skip |
| Fixture-static | 3 pass |
| `dotnet format --verify-no-changes`, Markdown links, supply chain (no vulnerable packages), third-party notices current | pass |
| Flakiness probe: the start-up, OAuth, recovery, key-store and backoffice host tests, three times | 168 pass each time |
| Linux artifact smoke on the frozen archive (`eng/smoke-artifact.sh`, real SQL Server, real Kestrel) | pass, 115 checks: install, restart, same-version upgrade, restore to a second directory with and without the key file, online backup, key loss, oversize bodies, secret-free logs |
| Artifacts | both archives verified against `SHA256SUMS`; built twice with identical hashes (initial build only; superseded by PR #21) |
| Not run | Docker build and run, the Compose sample profile, the Windows archive, real desktop clients, a real browser, HTTPS through a reverse proxy: owner UAT |

### Post-RC fix and dependency-update gates (`d37c1b8`, after PR #21 and Dependabot #16)

| Gate | Result |
| --- | --- |
| Restore and build (`dotnet build thesqlodatamcp.slnx --no-restore`, warnings are errors, NuGet audit on) | 0 warnings, 0 errors |
| Non-SQL tests (`Category!=SqlServerIntegration`, serialized `-m:1`) | 1,092 pass, 0 fail, 0 skip (Core 293, Integration 543, Persistence 82, Protocol 1, SqlServer 173); host tests ran with `TMPDIR=/dev/shm` because this shared VM's ext4 root disk intermittently stalls (WC-12) |
| Real SQL Server (local SQL Server 2025 `17.0.5075.4`, tmpfs data directory, serialized `-m:1`) | 26 pass, 0 fail, 0 skip (1m46s) |
| Fixture-static | 3 pass |
| `dotnet format --verify-no-changes`, Markdown links (repository and archive-shipped docs), supply chain (no vulnerable packages; xunit 2.9.3 legacy notice informational), third-party notices current | pass (notices regenerated for the dependency update; OData 8.x obsolete warnings suppressed with migration notes) |
| Adversarial QA | Post-RC QA on `fb26c1f`: FAIL (WC-01 P1, WC-02/03/04 P2, WC-05…WC-12 P3/docs); fix-candidate QA on `366e203`: PASS_WITH_MINORS (no P0/P1; QA-R1-01/02 fixed in `2a52fc2`); final delta QA on `963a6e2`: PASS_WITH_MINORS (no P0/P1; QA-R2-01…05 P3 fixed in `e907d29`); PR #21 merged as `8012cfc`, details in [qa-status.md](qa-status.md) |
| Artifacts and Linux smoke | Not run on the final candidate: the initial `aafee77` archives/smoke are superseded; rebuild both archives and rerun smoke at the final tagged commit after development/UAT |

Archives are not built at a final tag until the owner ends development and runs UAT (D-04); the initial `aafee77` hashes must not be published.

GitHub Actions is manual-only (decision D-03) and was not run: the local gates above are the evidence.

## Handoff §29 crosswalk

Verdicts: **EVIDENCED** — an automated test or script fails if the behaviour breaks, with no gap in the proof (a listed owner check is a confirmation in the owner's own environment, not a missing proof);
**PARTIAL** — the automated evidence is complete as far as the development environment allows and a named owner check
remains. The backlog acceptance asked for every row to be evidenced; the rows below are evidenced to that extent and the
rest is listed as owner UAT, not claimed.

| # | User outcome | Verdict | Automated evidence | Remains for the owner |
| --- | --- | --- | --- | --- |
| 1 | Download release/container | PARTIAL | `eng/publish-artifacts.sh` builds both archives deterministically (base image tags are pinned in the Dockerfile and can be overridden by digest for a release build); `eng/smoke-artifact.sh` installs the extracted Linux archive on a clean directory and drives it on real Kestrel against real SQL Server; `DeploymentAssetsTests` validate the image, Compose, environment file and systemd unit configuration | Build and run the Docker image and Compose sample (no Docker daemon was available in the cloud session); download from the published location; Windows archive |
| 2 | Configure SQL Server + persistent SQLite | PARTIAL | `SampleDeploymentSqlServerIntegrationTests` (sample database, overlay and configuration under the read-only login), `SecurityStoreHostTests` (key file, restart, restore), `GatewayConfigurationTests` (strict configuration, exit code 78), smoke restore into a second directory | A real second host, a Docker volume, the owner's own SQL Server and read-only login |
| 3 | Import optional Markdown/YAML | EVIDENCED | `SemanticOverlayImporterTests` (front matter, YAML + Markdown, unknown keys, malformed), `CatalogMergerTests` (no overlay), `GatewayHostStartupTests` (no overlay; a separate YAML + Markdown pair through configuration, where the YAML half is observed in the exposed-entity count and the Markdown half is only parsed; an invalid file leaves the host not ready or keeps the last revision), `JsonApiTests` and the sample deployment test (a front-matter file through configuration), `CatalogBootstrapCoordinatorTests`, `CatalogAdministrationTests`, `CatalogPipelineIntegrationTests` (real SQL) | Authoring an overlay for the owner's own database ([catalog authoring guide](guides/catalog-authoring.md)) |
| 4 | Start the app | EVIDENCED | `GatewayHostStartupTests` (liveness while blocked, readiness reasons, outage retry, invalid bootstrap), `ControlStoreRecoveryTests`, `SqlServerSourceFailureIntegrationTests` (real SQL: wrong password, missing database, unreachable server), real-process exit code 78 test, artifact smoke | Docker image, Windows archive and service wrapper start |
| 5 | Authorize a real MCP client via OAuth | PARTIAL | `OAuthFlowTests` (audience enforced at the protected endpoints, full code + PKCE flow without a test auth handler, discovery metadata, negative paths, an SDK MCP client driven by a real OAuth token until revocation), `eng/smoke_client.py` against the real Linux artifact | A real desktop MCP client and MCP Inspector doing their own discovery, registration and consent, over HTTPS (the second desktop client is still the owner's choice, ADR 0017 item 3) |
| 6 | Discover/inspect the catalog | EVIDENCED | `CatalogReadViewTests`, `CatalogBoundaryTests`, `McpTests` (search, describe: types, keys, relationships), `JsonApiTests` (catalog routes), `ODataTests` (service document and metadata), real-SQL `SqlServerCatalogExposureIntegrationTests` | A first-time reader's walk through a real client |
| 7 | Entity and analytical queries without SQL | EVIDENCED | `SqlServerQueryExecutionIntegrationTests`, `SqlServerVocabularyIntegrationTests` (golden values, escaped text matching, hostile text literals leave the source unchanged), `JsonApiSqlServerIntegrationTests`, `SqlServerQueryCompilerTests` (one parameterized `SELECT`, hostile literal absent from the SQL) | — |
| 8 | Equivalent base OData | PARTIAL | `CrossAdapterEquivalenceSqlServerIntegrationTests` (shared corpus over JSON `POST`, `QUERY`, MCP and OData on real SQL), `ODataSqlServerIntegrationTests`, `ODataTests` (Microsoft OData library reads metadata, collection, entity, errors), `ODataFilterSemanticsTests` | Excel Power Query and Power BI Desktop against `/odata` ([odata.md](odata.md) lists them as owner UAT). The corpus has 9 OData-expressible cases |
| 9 | JSON `QUERY` or `POST` | EVIDENCED | `JsonApiTests.PostAndQueryShareOneHandlerAndReturnTheCompactEnvelope`, `MethodsAreRestrictedAndQueryCanBeSwitchedOff`, the equivalence corpus on real SQL | `QUERY` through the owner's own proxy or client library; `POST` is always available |
| 10 | Revoke a client in the backoffice | PARTIAL | `AdminBackofficeTests` (revoking an authorization, client, session, approval token or deleting a client denies the next request), `OAuthFlowTests.EveryAdministrativeRevocationEndsAccessOnTheNextRequest`, `RevocationSurvivesARestartOfTheHost`, smoke (revocation, then a restart) | `/admin` in a real browser; a real client seeing its next request denied. No single test combines the backoffice route with a restart (the two halves are tested separately on the same store) |
| 11 | Restart without losing OAuth/catalog | PARTIAL | `OAuthFlowTests` (tokens, codes and refresh tokens survive a restart), `SecurityStoreHostTests`, `AdminBackofficeTests.AnUploadedOverlaySurvivesARestartAndNeverReExposesWhatWasHidden`, artifact smoke phases for restart, same-version upgrade, restore with and without the key file, online backup | Docker volume restart, version-to-version upgrade, restore on a second host |
| 12 | Source cannot write; docs accurate | PARTIAL | Real-SQL `EveryAdapterAnswersTheCorpusIdenticallyAndTheGatewayAccountCannotWrite` (the login is `db_datareader` only, eleven write or DDL statements are refused, the data fingerprint is unchanged after every adapter ran), the sample deployment test, the Compose, environment-file and install-guide consistency tests (`DeploymentAssetsTests`), the link check and the post-RC docs realignment (PR #21); adversarial QA rounds on SQL-14 to SQL-17 and post-RC QA | That the owner's production login is `db_datareader` only; the owner's first-timer read of the guides |
| 13 | Unsupported OData explicit; real clients | PARTIAL | `ODataTests.EverythingOutsideTheV1ProfileFailsExplicitlyWithAStatusAndCode` (request URLs, status and code, now including empty/blank system query options), write methods `405`, content negotiation `406`, capability matrix in [odata.md](odata.md) | Interoperability logs from a real OData client (none yet) |
| 14 | Windows/Linux downloads work | PARTIAL | Linux: artifact smoke on the frozen archive. Windows: archive built, hashed and checked statically only | A Windows run and the service wrapper; a Linux run on a second distribution |

The client matrix and the threat-by-threat security matrix are in [client-security-matrix.md](client-security-matrix.md).

## Owner decisions and checks before a final release

| Item | Needed from the owner |
| --- | --- |
| Release | PR #21 and Dependabot #16 are merged; after further development and the end-of-development UAT (D-04), tag `v1.0.0-rc.1` at the final `main` commit, rebuild both archives there and record the new hashes before publishing |
| Licence review | Decide with counsel whether `Microsoft.Identity.Client.NativeInterop` may be redistributed in the archives and image (see [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)) |
| Acceptance tests | Run the Milestone 4, 5 and 6 UAT checklists in [backlog.md](backlog.md) and report problems; they become fix steps |
| Second desktop MCP client | Choose the client required by ADR 0017 item 3 |
| Findings | Review the deferred P2/P3 list in [qa-status.md](qa-status.md); each has a reason and a trigger for reopening |
