# ADR 0024 — Standalone OAuth: approval-token authorization, public-client registration, reference tokens

- **Status:** Accepted for implementation (2026-12-21, SQL-10). The owner confirms by merging the delivery PR.
- **Date:** 2026-12-21

## Context

The gateway has no external identity provider (handoff §14): an AI assistant or HTTP client must obtain a bearer token
from the gateway itself. SQL-08 left every data route denied; SQL-09 gave OpenIddict persistent state, signing keys and
hashed approval tokens. SQL-10 turns that into a working, MCP-compatible OAuth 2.1 authorization server and replaces the
deny-by-default scheme with token validation. OpenIddict provides the protocol engine but no registration endpoint and
no user store, so the interactive step and RFC 7591 registration are the gateway's own code.

## Decision

### Endpoints

| Endpoint | Served by | Notes |
| --- | --- | --- |
| `/.well-known/oauth-authorization-server`, `/.well-known/openid-configuration` | OpenIddict | adds `registration_endpoint`; `S256` is the only PKCE method |
| `/.well-known/jwks` | OpenIddict | RS256 public keys from SQL-09 |
| `/connect/authorize` (GET form, POST decision) | gateway | approval-token page, below |
| `/connect/token` | gateway pass-through | `authorization_code` and `refresh_token` only |
| `/connect/revocation` | OpenIddict | RFC 7009 |
| `/connect/register` | gateway | RFC 7591, public clients only |
| `/.well-known/oauth-protected-resource[/mcp\|/api/v1\|/odata]` | gateway | RFC 9728 |

OAuth is mounted only when `Hosting:PublicBaseUrl` is set; otherwise those paths are `404` and every data route stays
`401`. The issuer is the public base URL; the resource identifiers are `<base>/`, `<base>/mcp`, `<base>/api/v1` and
`<base>/odata`. They name one resource server, so a token for any of them is accepted by every adapter. The only
scopes are `reporting:read` (always granted, as every authenticated caller has the same read-only access) and
`offline_access` (refresh token). The issuer, `authorization_servers` and the RFC 9207 `iss` are the same string
(a root issuer keeps its trailing slash).

### Authorization

The user-interactive step is an **approval token**: a one-time-created secret (`atk_…`) that the administrator generates
in the backoffice (SQL-11) and hands to the person authorizing a client. The authorization page shows the client name and
scope, asks for the token and offers Approve/Deny. The approval token is the only authorization secret; it never grants
data access by itself and is redeemable repeatedly until it expires or is revoked (one token can connect several
clients). The grant's subject is the approval-token id, so everything it authorized can be found and revoked together.
Because registration is anonymous, the page also shows the exact redirect address the code will be sent to, and a client name is
stripped of control, format (bidi override, zero width), separator and unassigned characters.

Hardening: antiforgery token plus a `SameSite=Strict`, HttpOnly cookie; `Cache-Control: no-store`,
`X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff` and a CSP with no `unsafe-inline` (the stylesheet is allowed by
hash, there is no script); every protocol parameter (exact redirect URI, PKCE, resource, scope, client) is validated by
OpenIddict **before** the page renders; a wrong token re-renders the form without saying why; rate limiting of 10 POSTs
per 5 minutes per remote address on the page, 60 per minute on the token and revocation endpoints; paths match case-insensitively
and ignore a trailing slash.

### Tokens

Authorization code (5 minutes), access token (`OAuth:AccessTokenLifetimeMinutes`) and refresh token
(`OAuth:RefreshTokenLifetimeDays`, rolling) are **reference tokens** stored hashed in the control store. The validation
handler checks the token and authorization entries on every request, so a revoked token, grant or client is refused on
the very next request and after a restart (nothing is cached in memory). The token endpoint re-checks that the approval
token behind a grant is still usable, so a revoked approval token cannot mint or refresh tokens. A replayed
authorization code is refused and revokes what its first redemption issued. A refresh token is single-use (rotation, reuse leeway 0). A token request may narrow the resources granted at authorization
but never widen them (`invalid_target`).

### Dynamic client registration

`POST /connect/register` accepts **public** clients only: `token_endpoint_auth_method` `none`, grant types
`authorization_code` (plus optional `refresh_token`), response type `code`, 1–5 redirect URIs that are `https` or
loopback `http`, with no fragment, userinfo or wildcard, a bounded body (8 KiB), JSON only. PKCE is recorded as a client
requirement. The number of clients is capped by `OAuth:DynamicRegistrationLimit`; when it is reached, unused clients older
than one hour are pruned before refusing with `429`. Registration is rate limited (20 per 10 minutes per address). A
maintenance service also prunes expired tokens/authorizations and abandoned registrations.

### Availability and administration

Until the control store is ready (SQL-09 initializer), everything except `/health/*` answers `503` and authentication is
not run, because OpenIddict builds its options from the key ring on the first authenticated request. Readiness also
reports `security-store-starting` until then. A `401` carries `WWW-Authenticate: Bearer resource_metadata="…"` pointing at
the metadata of the endpoint that was called. `OAuthAdministration` is the one place that revokes a token, a grant, every
grant of a client, a client, everything an approval token authorized, or all sessions; SQL-11's backoffice calls it.

## Consequences

- A real MCP/HTTP client can discover, register, authorize with PKCE, call the API and refresh; the integration tests
  drive the same host with no test authentication handler.
- There is no user model: authorization means "an administrator vouched for this client by giving an approval token".
  Per-user attribution or scopes finer than `reporting:read` are post-v1.
- `plain` PKCE, implicit, password and client-credentials flows do not exist. Confidential clients are post-v1.
- The 401 challenge advertises one metadata document per endpoint family; a client calling an unlisted path gets the
  root document.
