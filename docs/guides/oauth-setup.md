# OAuth setup and client access

Every data route (`/mcp`, `/api/v1`, `/odata`) needs an OAuth 2.1 access token issued by the gateway itself. There is no
user directory: **an administrator vouches for a client by giving the person connecting it an approval token.** The token
never grants data access by itself: it lets a person approve a client on the consent page. It is **reusable** (it can approve
several clients and sessions) until it expires or is revoked, so give each person or tool its own token.

## Requirements

- `Hosting:PublicBaseUrl` set to the https URL clients use (loopback `http` is accepted for local tests), in ASCII; for an
  internationalized host name use its punycode (`xn--…`) form. Without it the OAuth endpoints do not exist and the data
  routes answer `401`.
- `Admin:BootstrapToken` set, so you can sign in to `/admin` and create approval tokens.
- The adapters you want switched on (`Features:Mcp`, `Features:OData`, `Features:JsonApi`).

## The flow for one client

1. **Create an approval token.** Sign in to `https://<host>/admin` with the bootstrap token, open *Approval tokens*, give it
   a name (who or what it is for) and an optional lifetime (1 to 365 days; no value means it does not expire), create it.
   The secret (`atk_…`) is shown **once**. At most 100 tokens can be active.
2. **Give the token to the person connecting the client** through a private channel.
3. **The client registers itself** (dynamic client registration, public clients, `POST /connect/register`) and starts
   the authorization-code flow with PKCE (`S256` only). MCP clients do this automatically from the endpoint URL below.
4. **The consent page** shows the client name and its redirect address and asks for the approval token. Approve and the
   client receives an access token (60 minutes by default) and, if it asked for `offline_access`, a single-use refresh
   token (30 days by default).

| Endpoint to give the client | URL |
| --- | --- |
| MCP (Streamable HTTP) | `https://<host>/mcp` |
| JSON query API | `https://<host>/api/v1` (`POST` or `QUERY` on `/api/v1/query`) |
| OData | `https://<host>/odata` |
| Discovery (clients read it themselves) | `/.well-known/oauth-authorization-server`, `/.well-known/oauth-protected-resource` (also `/mcp`, `/api/v1`, `/odata` suffixes) |

Scope is `reporting:read` (plus `offline_access`). Registered clients may use only ASCII `https` redirect URIs or ASCII
`http` on `localhost`/`127.0.0.1`/`[::1]`; an internationalized host must use its punycode (`xn--…`) form (non-ASCII
redirect URIs are refused with `invalid_redirect_uri`). A token issued for any of the three resources is accepted by all
three adapters, because they are one resource server.

Settings: `OAuth:AccessTokenLifetimeMinutes` (1 to 1440), `OAuth:RefreshTokenLifetimeDays` (1 to 365),
`OAuth:DynamicRegistrationLimit` (1 to 10000; registrations beyond it are refused). Clients that registered but were never
approved are removed after about 15 to 30 minutes, so approve promptly.

## Clients

| Client | State |
| --- | --- |
| Any MCP client that supports OAuth with dynamic registration | The flow is exercised by the scripted client `eng/smoke_client.py` (source repository only, not in the archives) and the host tests. A named desktop client and MCP Inspector are owner UAT (milestone 5 checklist). |
| OData clients | Must be able to send `Authorization: Bearer <token>`. Excel Power Query and Power BI Desktop are owner UAT. Tools that can only use Azure AD or basic authentication cannot connect in v1 (external identity providers are post-v1). |
| Scripts and BI tools using the JSON API | Complete the flow once, keep the refresh token in a secret store, refresh before the access token expires. |

Quick end-to-end test with the scripted client. It exists in the repository only (not in the archives), is written for the **sample**
catalog (it expects `sales.Orders` and no `hr` entities) and it creates real approval tokens and clients in the store it talks to, so use
it against a throwaway or sample deployment:

```bash
python3 eng/smoke_client.py full --base https://gateway.example.com --admin-token "$ADMIN_BOOTSTRAP_TOKEN" --state ./state.json
```

## Revoking access

In `/admin` → *OAuth*:

| Action | Effect |
| --- | --- |
| *Revoke* an authorization | That grant's tokens stop working on the next request |
| *Revoke grants* of a client | Every grant the client holds; the client record stays |
| *Delete* a client | Removes the client record (revoke its grants first if it has any) |
| *Revoke every OAuth session* | Emergency: every client must re-authorize |

*Approval tokens* → revoke: the token can no longer authorize, **and the sessions it authorized are revoked too**.
Revocation takes effect on the next request and survives a restart ([what a restore keeps](backup-restore.md#what-a-restore-keeps)).

Backoffice sessions last 30 minutes and cannot be extended (at most 10 at a time). An OAuth client that keeps refreshing
stays signed in (each refresh token is single-use and lasts `OAuth:RefreshTokenLifetimeDays`, and a new one is issued on
every refresh); there is no absolute session limit. A session ends when its grant is revoked **or when the approval token
that authorized it expires or is revoked**: the next refresh then fails with `invalid_grant`.

## Hardening checklist

- Serve only over https; the admin cookie is `Secure` when `PublicBaseUrl` is https.
- Behind a proxy set `Hosting:TrustedProxies`/`TrustedNetworks`, or all callers share one rate-limit bucket.
- Give approval tokens an expiry, one per person or integration, and revoke them when the person leaves.
- Allow browser origins for MCP only if a browser client needs them (`Mcp:AllowedOrigins`); the default allows none.
- Read the audit trail in `/admin` after changes: sign-ins, token creation and revocation, overlay activation.
