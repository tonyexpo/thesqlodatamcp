# Decisions — thesqlodatamcp

Single decision log to read, newest last. Detailed records (context, options, consequences) live in
[`decisions/`](decisions/0001-project-identity.md). Accepted ADRs are not rewritten: a changed decision gets a new ADR that
supersedes the old one and a new row here. The product baseline remains [the handoff](AI_DATA_GATEWAY_HANDOFF.md).

## Workflow decisions

| ID | Date | Decision | Consequence |
| --- | --- | --- | --- |
| D-01 | 2026-11-17 | Development workflow aligned across owner repositories (`AGENTS.md` core): design with the owner, delegated step/range development, per-step adversarial QA sub-agent with the same model, P0–P3 severity, delivery as a PR per range, UAT at milestone end. | Replaces the technical-lead skill, the fixed dev-senior sub-agent, `development-state.md`, dated QA reports and work queues (all in Git history). |
| D-02 | 2026-11-30 | Milestone 2 delivery for this project: SQL-00 defaults approved; local gates are the oracle (no GitHub Actions); one adversarial QA round every four development steps; push and PR at each QA; the owner merges between checkpoints. | M2 runs in two blocks (S1–S4, S5–S8) with QA0/Q1/Q2; `AGENTS.md` repository specifics updated; evidence and counts stay in `status.md`/`qa-status.md`. |
| D-03 | 2026-12-02 | GitHub Actions automatic CI is disabled for this repository: `.github/workflows/ci.yml` runs only on manual `workflow_dispatch`. The owner's Actions minutes are exhausted; local adversarial gates remain the oracle and GitHub CI runs only on owner request. | Pushes and pull requests no longer start CI or consume minutes; PRs are reviewed and merged on local evidence; the owner triggers the workflow manually when needed. |
| D-04 | 2026-12-23 | The owner directed direct merges without the PR workflow for this repository and deferred UAT until the end of development; supersedes the PR/owner-merge part of D-01/D-02 for this repository. | PR #21 and Dependabot #16 were merged into `main` by the development chat; post-merge status/docs updates are committed directly to `main`; UAT checklists stay pending until development ends; tag and release still require the owner's explicit decision. |

## Architecture decisions

| ADR | Date | Decision | Status |
| --- | --- | --- | --- |
| [ADR 0001](decisions/0001-project-identity.md) | 2026-07-18 | Project identity and repository continuity | Accepted |
| [ADR 0002](decisions/0002-dotnet-identifiers.md) | 2026-07-19 | .NET solution and identifier naming | Accepted |
| [ADR 0003](decisions/0003-protocol-identity-catalog-libraries.md) | 2026-07-19 | Protocol, identity, and catalog library baseline | Accepted |
| [ADR 0004](decisions/0004-sqlserver-test-infrastructure.md) | 2026-07-21 | Disposable SQL Server test infrastructure | Accepted |
| [ADR 0005](decisions/0005-solution-build-and-ci-baseline.md) | 2026-07-20 | Solution, build, and CI baseline | Accepted |
| [ADR 0006](decisions/0006-technical-catalog-core-model.md) | 2026-07-21 | Provider-neutral technical catalog core | Accepted |
| [ADR 0007](decisions/0007-sqlserver-type-mapping.md) | 2026-07-21 | SQL Server catalog type mapping | Accepted |
| [ADR 0008](decisions/0008-sqlserver-introspection-foundation.md) | 2026-07-22 | SQL Server introspection foundation | Accepted |
| [ADR 0009](decisions/0009-sqlserver-relational-metadata-introspection.md) | 2026-07-23 | SQL Server relational metadata introspection | Accepted (FK target-exclusion behaviour superseded by ADR 0018) |
| [ADR 0010](decisions/0010-semantic-overlay-import-validation.md) | 2026-08-17 | Semantic overlay Markdown/YAML import and validation | Accepted |
| [ADR 0011](decisions/0011-merged-catalog.md) | 2026-08-17 | Merging the semantic overlay into the technical catalog | Accepted |
| [ADR 0012](decisions/0012-catalog-revision-lifecycle.md) | 2026-08-22 | Catalog revision lifecycle model | Accepted |
| [ADR 0013](decisions/0013-catalog-revision-persistence.md) | 2026-09-06 | SQLite/EF Core control store and durable `CatalogRevisions` storage | Accepted |
| [ADR 0014](decisions/0014-catalog-activation-and-bootstrap-modes.md) | 2026-09-06 | Atomic catalog activation, last-valid rollback, and bootstrap modes | Accepted |
| [ADR 0015](decisions/0015-catalog-deserialization-and-search-index.md) | 2026-09-06 | Catalog JSON→domain deserialization and in-memory search index | Accepted |
| [ADR 0016](decisions/0016-cqm-v1-contract.md) | 2026-10-28 | CQM v1 contract and strict structural validation | Accepted (bounded structural slice, 2026-11-04) |
| [ADR 0017](decisions/0017-v1-support-matrix.md) | 2026-12-02 | v1 support matrix (SQL Server versions, artifacts, clients, exposure, public guide) | Accepted |
| [ADR 0018](decisions/0018-catalog-exposure-diagnostics-public-guide.md) | 2026-12-02 | Catalog exposure options, named diagnostics, and the public guide | Accepted (2026-12-02) |
| [ADR 0019](decisions/0019-cqm-binding-snapshot-and-limits.md) | 2026-12-02 | CQM binding, snapshot isolation, and query limits | Accepted (2026-12-02) |
| [ADR 0020](decisions/0020-cqm-execution-engine.md) | 2026-12-02 | CQM normalization, planning, compilation, and execution | Accepted (2026-12-02) |
| [ADR 0021](decisions/0021-gateway-host-lifecycle.md) | 2026-12-02 | Gateway host lifecycle, readiness, configuration validation, and trust boundary | Accepted (2026-12-02) |
| [ADR 0022](decisions/0022-json-http-api.md) | 2026-12-21 | JSON/HTTP API contract, deny-by-default access, engine seam, and SQL-05 text/date corrections | Accepted for implementation (SQL-08); owner confirms by merge |
| [ADR 0023](decisions/0023-control-store-security-state.md) | 2026-12-21 | Security state in the control store: master key/key file, signing keys, Data Protection, approval tokens, audit, REL-NAME | Accepted for implementation (SQL-09); owner confirms by merge |
| [ADR 0024](decisions/0024-standalone-oauth.md) | 2026-12-21 | Standalone OAuth: approval-token authorization, public-client DCR, reference tokens, resource metadata, revocation | Accepted for implementation (SQL-10); owner confirms by merge |
| [ADR 0025](decisions/0025-protected-backoffice.md) | 2026-12-21 | Protected backoffice: separate admin session, audited operations, catalog recovery/retention, permanent source-failure classification | Accepted for implementation (SQL-11); owner confirms by merge |
| [ADR 0026](decisions/0026-odata-read-only-profile.md) | 2026-12-22 | OData v1 read-only profile: library use without a query bypass, entity-set/property naming, type mapping, paging and explicit unsupported features | Accepted for implementation (SQL-12); owner confirms by merge |
| [ADR 0027](decisions/0027-mcp-streamable-http-surface.md) | 2026-12-22 | MCP Streamable HTTP surface: stateless transport, Origin and input limits, seven strict tools, tool-error model, Markdown as data | Accepted for implementation (SQL-13); owner confirms by merge |
| [ADR 0028](decisions/0028-hardening-recovery-and-supply-chain.md) | 2026-12-22 | Hardening: fail-closed key state, single-instance lock, readiness probe, bounded admission, schema-drift code, log floor, supply-chain audit; corrects the lock wording of ADR 0016 and adds `cqm.distinctOrderNotSelected` | Accepted for implementation (SQL-15); owner confirms by merge |
| [ADR 0029](decisions/0029-packaging-and-deployment.md) | 2026-12-22 | Packaging: deterministic self-contained Linux/Windows archives, container image and Compose, sample deployment, exit code 78 configuration failures, generated third-party notices, quiet first start. | Accepted for implementation (SQL-16); owner confirms by merge |

## Pending owner decisions

- Choose the second desktop MCP client (ADR 0017 item 3); it blocks SQL-13 acceptance only.

See [backlog.md](backlog.md).
