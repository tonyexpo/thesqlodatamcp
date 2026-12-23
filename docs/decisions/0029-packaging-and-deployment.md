# ADR 0029 — Packaging and deployment

- **Status:** Accepted for implementation (2026-12-22, SQL-16). The owner confirms by merging the delivery PR.
- **Date:** 2026-12-22

## Context

Milestone 6 delivers the gateway as something an operator can install. The owner needs Windows and Linux without a .NET
install, a container path, a sample to evaluate it, and guides. No Docker daemon is available in the development sandbox.

## Decision

1. **Two artifact kinds.** Self-contained `linux-x64` (`.tar.gz`) and `win-x64` (`.zip`) archives built by
   `eng/publish-artifacts.sh` with fixed timestamps and sorted entries, so the same source gives the same SHA-256; each holds
   the published application, `sample/`, the operator guides, the security/OData/CQM documents, `LICENSE`,
   `THIRD-PARTY-NOTICES.md`, the notices of both bundled runtime packs and the launcher or unit file. A container image is
   built from the `Dockerfile` (framework-dependent publish on the ASP.NET runtime image, non-root user, `/data` volume).
2. **Configuration stays environment-first.** No installer, no generated secrets. Unknown top-level sections are refused at
   start (near misses in environment variables only, so other programs' variables are ignored), and every configuration
   failure exits with code 78 and a message without stack trace or secrets; supervisors must not restart-loop on 78.
3. **The sample is a different thing from a deployment.** `deploy/sample/` holds a database script, a catalog overlay and a
   configuration whose reader login has `SELECT` on schema `sales` only (and an explicit `DENY` on the audit table); tests
   run the real script against SQL Server and prove the login cannot read `hr`, write or run DDL. The Compose `sample` profile
   starts a throwaway SQL Server for evaluation only.
4. **Evidence is local and layered.** Assets that cannot run here are guarded by tests of what can be checked: the Compose
   and install-guide settings are fed to the real configuration binder, the unit file's `Environment=` lines are parsed
   as systemd does, every Compose variable is documented, and the Dockerfile properties are asserted. `eng/smoke-artifact.sh`
   runs a real archive against real SQL Server through install, restart, same-version upgrade, restore to another directory,
   key loss and an online-backup restore. The Docker image, the Compose sample profile and the Windows archive are owner UAT.
5. **Third-party notices are generated.** `eng/third-party-notices.py` lists every shipped NuGet package with its SPDX
   licence, declared copyright and project link from the restored graph; `--check` fails on drift. Legal review is the owner's.
6. **First start is quiet.** The control store is switched to write-ahead logging inside the migration gate, before the catalog
   startup and the key ring initialiser write side by side; the Data Protection warm-up that read the key ring before the
   tables existed is removed. A clean install logs no error-level entry.

## Consequences

The release is reproducible and checkable from source. Container behaviour is unproven until the owner builds the image.
`/health/ready` reports startup and control-store state, not a later SQL Server outage; operators monitor data-call errors.
