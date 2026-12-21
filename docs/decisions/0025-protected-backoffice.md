# ADR 0025 — Protected backoffice: separate admin session, audited operations, catalog recovery and retention

- **Status:** Accepted for implementation (2026-12-21, SQL-11). The owner confirms by merging the delivery PR.
- **Date:** 2026-12-21

## Context

Handoff §15 asks for a minimal backoffice to operate the gateway without shell access: check the source, issue and
revoke approval tokens, revoke OAuth access, upload and activate semantic overlays, recover a bad catalog and read an
audit trail. SQL-09 provides the stores (approval tokens, admin audit, catalog revisions) and SQL-10 the OAuth
administration API. The backoffice must never become a second data path: no raw SQL, no token listing, no way for an
OAuth data token to reach it.

## Decision

### Exposure and authentication

- The surface lives under `/admin` and exists only when `Admin:BootstrapToken` is set (32–512 characters, never a
  placeholder, validated at startup). Without it every `/admin` path answers `404`, so a deployment without a
  backoffice has no sign-in endpoint to attack.
- Sign-in is one anonymous page: the operator presents the bootstrap token. It is compared through SHA-256 of both
  values with a constant-time comparison (empty and over-long input never match). Failure shows a generic message,
  sets no cookie and is audited with the client address.
- A successful sign-in issues a cookie session (`TheSqlODataMcp.Admin`: HttpOnly, SameSite=Strict, Secure over HTTPS,
  path `/admin`, session cookie without a persistent expiry). The session is **absolute: 30 minutes, never slid**. Each
  session also has a random identifier registered server-side (at most 10 live sessions, oldest evicted), so logout,
  expiry and a process restart end a session immediately even if the cookie was copied.
- The `GatewayAdmin` policy accepts only that cookie scheme. An OAuth bearer token never opens the backoffice, and the
  admin cookie (path-scoped to `/admin`, and not a validation scheme of the data policy) never reaches a data route.
- Brute force: sign-in POSTs are limited to 5 per 5 minutes per client address (the rate limiter sees the forwarded
  address only when trusted proxies are configured). There is deliberately no global lockout, which would let an attacker
  lock the operator out; the token is long and random.
- Every POST validates the antiforgery token (same cookie machinery as the OAuth consent page) before any action. All
  pages are `no-store`, framed never, and carry the CSP of the OAuth page (no script, no external resource). Request
  bodies are capped (16 KiB forms, 14 MiB for the overlay upload) and over-long or over-numerous form fields answer `400`.

### Operations (all audited with identifiers and counts only)

| Page | Actions |
| --- | --- |
| Dashboard | readiness, active revision, entity count, token/client counts; **source test**: one bounded (30 s) introspection that reports only a stable code (`source.ok`, `source.unavailable`, `source.timeout`, `source.loginFailed`, `source.permissionDenied`) |
| OAuth | list clients and authorizations (no token value, ever); revoke an authorization; revoke all grants of a client; delete a client; revoke every session |
| Approval tokens | create (secret shown once, in the creating response only), list (name, id, dates, state), revoke |
| Catalog | upload a Markdown (+ optional YAML) overlay: **validate only** or **validate and activate**; refresh the technical catalog; recover the last valid revision; activate an earlier valid revision (rollback); export the active merged catalog as canonical JSON; prune old revisions |
| Audit | the newest 100 events of the bounded trail |

**Revoking an approval token always revokes the sessions it authorized.** The backoffice operation performs both calls
(`ApprovalTokenStore.RevokeAsync` and `OAuthAdministration.RevokeApprovalTokenSessionsAsync`) so access, refresh and
authorization entries bound to that token are denied on their next use and after a restart; there is no UI path that
revokes only the token.

### Catalog operations live in Persistence

The web assembly may only see a `CatalogReadView` (TS-01). `CatalogAdministration` therefore sits beside
`CatalogStartupRunner`: it introspects, imports overlay text, merges, stores and activates, and returns only a view plus
stable codes. The host applies an activated result to `GatewayCatalog` and `GatewayReadiness` — catalog first, then
readiness — so a successful backoffice activation also repairs a gateway that was not ready (a source outage cleared, a
corrupt stored revision, a permanent source rejection fixed).

- **Overlay text follows the active revision** (table `OverlaySources`, an append-only log of the newest 50 rows plus the newest row of every revision still listed for rollback, so at most 100 rows). Every
  administrator activation, every rollback and every startup rebuild that used an uploaded overlay appends a row linked to
  the revision it produced: the overlay text that built it, or an empty *marker* meaning "no uploaded overlay". The newest
  row is the overlay in force, and one rule decides the overlay at startup, on every restart and on refresh: **the newest
  uploaded text wins, otherwise the configured bootstrap files, otherwise none.** A restart, a refresh and a rollback
  therefore never undo one another, and an uploaded overlay is never dropped, so a restart cannot re-expose an entity an
  administrator hid. Activation and its log row commit in one transaction that an aborted request cannot cancel. The
  catalog page states which overlay is in force. The text is data: never injected into tool descriptions or instructions,
  never logged or audited. Limits: Markdown 8 MiB, YAML 4 MiB, checked on the declared length before reading. Pruning
  revisions also drops the log rows of the deleted revisions.
- **Last-valid guarantee.** An invalid overlay is rejected before anything is activated; a merge failure is stored as a
  failed revision and never activated. A failed or unreadable revision can never be activated (rollback refuses it).
- **Recovery (Q3-10).** `RecoverLastValidAsync` changes nothing when the active revision is valid, but it still hands the
  host that revision, so a gateway left not-ready by a startup failure serves it again. When the active revision is
  corrupt or missing it activates the newest stored revision that still maps back to a valid merged catalog. Refresh
  rebuilds a corrupt revision from the source.
- **The startup loop yields.** Once the backoffice has activated a catalog, the startup retry loop stops: it can no longer
  overwrite that decision with an older result or flip readiness back to not-ready.
- **Retention (ADR-0014-LIM).** `PruneAsync` keeps the newest N (default 20, never fewer than 3 through the UI), the active
  revision and the newest valid one, and deletes the rest in bounded chunks. Nothing prunes automatically.
- **Concurrency.** Heavy operations (source test, overlay apply, refresh, recover, rollback, prune) are serialized by one
  gate; a second request while one runs answers `409` instead of queuing. Activation timestamps stay strictly monotonic.

### Source failures (Q3-03)

`CatalogSourceUnavailableException` carries `Code` and `IsPermanent`. The SQL Server source marks a rejected login
(18456, which also accompanies an inaccessible database) and missing permissions (229/230/262/297/300/916) as permanent
with `source.loginFailed` / `source.permissionDenied`; everything else (network, timeout, server down) stays transient.
SQL Server also reports an offline, recovering or missing database as 18456, so startup tolerates a bounded grace: a
permanent rejection is retried at `Catalog:RetrySeconds` for three consecutive attempts and only then ends the loop.
Readiness reports `source-login-failed` or `source-permission-denied` from the first rejection instead of the generic
`source-unavailable`; the operator fixes the login, grants or database and then refreshes from the backoffice or restarts. Provider messages stay in the inner exception and never reach readiness, logs or pages.

## Consequences

- An uploaded overlay outranks the bootstrap files, so editing the bootstrap file after an upload has no effect until a
  new overlay is uploaded; there is no "clear uploaded overlay" action in v1 (carried over).
- The backoffice has no per-user identity: it is one operator role guarded by one secret. Rotating the secret ends all
  sessions on the next restart. Multi-user administration is post-v1.
- The control store backup must include the `-wal`/`-shm` files (ADR 0024); uploaded overlay text is part of it.
- A source test and a refresh each cost one introspection; they are rate-limited only by the single-operation gate.
