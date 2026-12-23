# ADR 0028 — Hardening, recovery and supply chain

- **Status:** Accepted for implementation (2026-12-22, SQL-15). The owner confirms by merging the delivery PR.
- **Date:** 2026-12-22

## Context

Milestone 6 hardens the finished gateway. The threat model of handoff §20 is documented in [security.md](../security.md); this
record settles the design choices that go beyond fixing individual findings.

## Decision

1. **Fail closed on key state.** A control store that already holds encrypted state is never given new keys. A missing or
   wrong master key leaves the gateway alive but not ready with a stable reason (`security-key-mismatch`); the initializer
   keeps retrying so a corrected key file is picked up without a restart. A database from a newer binary
   (`control-store-newer-than-binary`) is refused and never modified.
2. **One instance per control store.** An exclusive `<db>.lock` file is held for the process lifetime and taken by the key
   initializer and the catalog startup alike (`control-store-in-use`): a refused instance neither migrates nor activates. v1 is single-instance by design; multi-replica needs the post-v1 SQL Server control store.
3. **Readiness reflects reality.** `/health/ready` re-probes the store on a short cache through a fresh, unpooled connection
   (read a table every healthy store has, take the write lock) and flips when the file disappears, is replaced, corrupts or
   turns read-only; a full disk is not detectable without writing and is reported by the failing request instead; `/health/live` never depends on it.
4. **One error surface.** A last-resort middleware converts control-store failures to `503` + `Retry-After` and everything
   else to a generic `500` problem document with a trace id, independent of the environment; a malformed or oversized request
   (`BadHttpRequestException`) is left to Kestrel's 4xx. Public execution errors carry one fixed
   sentence per code; provider text never reaches a caller.
5. **Bounded admission.** Concurrency permits keep a bounded waiting queue; beyond it requests are shed as `execution.busy`.
   An overall deadline wraps execution; a result cut short cancels the command instead of draining it. Startup rejects
   configurations that can exhaust the host (`MaxConcurrentQueries` above the driver pool, permits × result budget above 1 GiB).
6. **Schema drift is a stable code.** Source errors that mean a missing object or column (206, 207, 208, 4104, 4121) map to
   `execution.sourceSchemaChanged` (503), logged as a failure, without object names. Value-driven errors stay `execution.failed`.
   Every column counts against the result byte budget, not only text and binaries.
7. **Log floor.** Framework categories that can print request lines, tokens or SQL are held at Warning in the host itself; after
   the configuration is bound, rules that would lower a floor category (provider-scoped, longer category) are raised, so a
   permissive configuration cannot leak them. Trace is unsupported for production.
8. **Token transport.** Access tokens are read only from the `Authorization` header.
9. **YAML aliases refused.** The overlay importer rejects aliases and merge keys (an anchor nothing references is harmless); there is no feature that needs them.
10. **Supply chain.** NuGet audit is part of restore, sources are pinned to nuget.org, Dependabot is enabled, and
    `eng/verify-supply-chain.sh` is the local oracle (GitHub Actions stays manual, D-02/D-03).
11. **Sessions (owner-visible default).** Refresh tokens keep sliding expiry; revocation is the control. An absolute session
    lifetime is a possible later owner decision and is recorded as a known limit.
12. **Corrections to earlier records.** ADR 0016 describes CQM schema evaluation as serialized by a lock; the implementation
    evaluates against a per-thread schema instance and takes no lock (behaviour unchanged, wording superseded here). A
    `distinct` query ordered by an expression it does not select is a stable `cqm.distinctOrderNotSelected` validation error
    instead of a SQL Server failure (SQL 145).

## Consequences

Operators see a precise reason when a restore goes wrong instead of a silent empty store. A burst degrades into fast `503`
responses instead of unbounded queues. Running two instances against one store is refused rather than corrupting state.
