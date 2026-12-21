# ADR 0023 — Security state in the control store: key material, signing keys, approval tokens, audit

- **Status:** Accepted for implementation (2026-12-21, SQL-09). The owner confirms by merging the delivery PR.
- **Date:** 2026-12-21

## Context

SQL-09 gives OAuth (SQL-10) and the backoffice (SQL-11) somewhere safe to keep state. The handoff §14/§16 asks for
persistent OpenIddict entities, hashed one-time approval tokens, a minimal admin audit and "crypto/data-protection
material if not externally configured", with restricted permissions on the SQLite file and the key material. The
acceptance criterion is: restart keeps state without plaintext secrets, and backup/restore with key material is
rehearsed. A spike also showed that OpenIddict 7.6 requires at least one **asymmetric** signing key, so signing keys
cannot simply be derived from a secret.

## Decision

### Where secrets live

- **Master secret.** One 256-bit master secret per installation. It comes from `Security:MasterKey` (base64, 32–128
  bytes, environment or secret store) or, when that is empty, from a key file `<control-store file>.keys` created once
  with owner-only permissions (`0600`, atomic create-new, JSON `{ "Version": "1", "MasterKey": "…" }`). It is **never**
  stored in the database, so a copy of the SQLite file alone reveals no usable secret. An unreadable, malformed or
  mismatching key file/secret keeps the security surface unavailable (logged, retried); the gateway never replaces a
  key it cannot read, because that would silently invalidate every issued token.
- **Derived keys.** Purpose-bound keys come from the master secret with HKDF-SHA256 (`openiddict-encryption-v1`,
  `signing-key-encryption-v1`, `data-protection-xml-v1`); no key is reused across purposes.
- **Authenticated encryption.** `SecretBox` is AES-256-GCM with a version prefix and associated data that binds a value
  to its row and purpose.

### What is persisted (one SQLite control store, one EF context)

| Table | Content |
| --- | --- |
| OpenIddict applications, authorizations, scopes, tokens | EF Core stores; reference tokens are stored by hash (the value handed to the client is never stored); refresh-token and code payloads are JWE-encrypted with the master-derived `openiddict-encryption-v1` key, access-token payloads are signed (not encrypted) JWTs |
| `CryptographicKeys` | RSA-2048 OpenIddict signing keys, PKCS#8 encrypted with `SecretBox`; one active, retired keys stay for verification |
| `DataProtectionKeys` | ASP.NET Core key ring; every element's secret is encrypted by the master-derived key |
| `ApprovalTokens` | `Id`, `Name`, SHA-256 hash, `CreatedAt`, `ExpiresAt`, `RevokedAt`, `LastUsedAt` |
| `AdminAuditEvents` | `Timestamp`, `Action`, `Outcome`, sanitized `DetailsJson`; the newest 10,000 are retained |

The control store still holds no metrics, reports, saved queries, chats or query results (a schema test lists every
table). The OpenIddict symmetric encryption key is derived, not stored.

### Approval tokens

A generated secret is `atk_` + 43 base64url characters (256 random bits) and is shown once. Only its SHA-256 is stored.
Redemption rejects malformed or over-long input before hashing, looks the hash up (an attacker cannot choose a hash
prefix), re-compares in constant time, and returns the same `null` for unknown, expired and revoked tokens. At most 100
tokens may be active. An approval token never grants data access; SQL-10 binds an authorization to its id so that
revoking the token cuts off the sessions it authorized.

### Audit

`AdminAuditStore` accepts only short lowercase action/outcome tokens and up to ten detail entries whose values are
control-character-stripped and truncated to 200 characters. Callers pass identifiers and counts, never secrets or data.

### Startup order and availability

`ControlStoreInitializer` runs before the catalog pipeline and independently of the reporting source: it creates the
database file with `0600` (and tightens an existing file, closing Q3-09), migrates, loads or creates the signing key
and only then marks the control store ready. Until then OAuth, token validation and the backoffice answer 503; liveness
is unaffected. Transient failures retry after `Catalog:RetrySeconds`. Data Protection persists through
`ControlStoreXmlRepository` plus an encryptor/decryptor pair, so the key ring survives restarts and restores.

### Backup and restore

A restorable backup is the SQLite file **and** the master secret (the key file or the configured value). Restoring the
file without its master secret fails safe: the key ring never loads and no new signing key is created. Rotating the
master secret is a future operation (it needs re-encryption); until then, treat the secret like the database.

### Relationship names (REL-NAME)

An overlay relationship may not reuse the name of a foreign-key relationship discovered on the same entity: the merge
fails with `merge.relationshipNameCollision` and a path to the offending name. A name therefore identifies exactly one
join path and `CqmBinder` never meets two same-named candidates; names stay case-sensitive like the binder.

## Consequences

- Operators must back up the key file/secret with the database and keep both out of source control.
- Windows relies on the folder ACL: the permission tightening is a no-op there and the guides (SQL-16) must say so.
- Signing-key rotation, master-secret rotation and encrypted-at-rest SQLite remain future work.
