# Troubleshooting

Start with `curl -s http://127.0.0.1:8080/health/ready` and the process log. Neither ever contains a secret, a connection
string, a token or returned data.

## The process does not start

A configuration error prints a message and **exits with code 78**; it will not fix itself, so supervisors should not
restart-loop on it:

```text
thesqlodatamcp cannot start: the configuration is invalid.
 - Unknown configuration section 'Hostng'. Did you mean 'Hosting'?
 - DataSource:IncludedSchemas must contain at least one schema; discovery never falls back to dbo.
```

| Message | Fix |
| --- | --- |
| `Unknown configuration section 'X'. Did you mean 'Y'?` | A misspelled top-level section in a file or environment variable (`Hostng__PublicBaseUrl`). Unknown *keys* inside a section are rejected too. |
| `DataSource:ConnectionString is required.` / `…IncludedSchemas…` | Set them; there is no default schema. |
| `ControlStore:ConnectionString …` | A plain file path (`Data Source=/var/lib/thesqlodatamcp/gateway.db`), not in-memory, not a directory, not a `file:` URI. |
| `Admin:BootstrapToken is too predictable / must be between 32 and 512 characters` | Generate one: `openssl rand -base64 48`. Leave it empty to disable the backoffice. |
| `Hosting:PublicBaseUrl must use https …` | Use the https URL clients see. Plain http is accepted for loopback only. |
| `Hosting:PublicBaseUrl must contain only ASCII characters …` | Use the punycode (`xn--…`) host form for an internationalized name. |
| `Hosting:TrustForwardedHeaders requires an explicit … TrustedProxies or TrustedNetworks` | List your reverse proxy. |
| `Query:MaxPageSize must be between 1 and 5000 …`, `Query:MaxJoins … 8`, `Query:MaxGroupByFields … 12`, `Query:MaxExpressionDepth … 31` | The value is above the published CQM/request-boundary cap; lower it. |
| `Query:MaxConcurrentQueries x Query:MaxResultBytes must not exceed 1073741824` | Lower one of them. |

Other failures: `Couldn't find a valid ICU package` on Linux → install `libicu` or set
`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`; `Address already in use` → another process holds the port (`ASPNETCORE_URLS`);
`SSL`/`libssl` errors on Linux → install OpenSSL 3.

## Readiness reasons

`/health/live` is `200` whenever the process is up. `/health/ready` is `200` only when the control store is migrated, the
keys are loaded, a catalog is active and the source is reachable (as the bootstrap mode requires). Otherwise `503` with:

```json
{"status":"not-ready","reason":"security-key-mismatch"}
```

| Reason | Meaning | What to do |
| --- | --- | --- |
| `starting` | Startup is in progress | Wait; if it stays, read the log for the step that is stuck |
| `security-store-starting` | The control store is being opened, migrated, keys loaded | Wait a few seconds |
| `control-store-unavailable` | The SQLite file cannot be opened or written (missing directory, wrong owner, read-only volume, deleted or corrupt) | Check the path and ownership (`0700` directory, service account); it recovers by itself. A full disk does not change readiness: writes answer `503 gateway.storeUnavailable` until space returns |
| `security-key-mismatch` | The store holds encrypted state and the key file or `Security:MasterKey` is missing or wrong | [Restore the right key](backup-restore.md#the-key-file-is-missing-or-wrong); no restart needed |
| `control-store-newer-than-binary` | The store was written by a newer gateway | Run the newer program, or restore a backup from this version ([upgrade](upgrade.md#roll-back)) |
| `control-store-in-use` | Another process holds `<db>.lock` | Stop the other instance; this one becomes ready by itself |
| `source-unavailable` | SQL Server is not reachable (network, DNS, firewall, server down) | Fix connectivity; it retries every `Catalog:RetrySeconds` |
| `source-login-failed` | SQL Server rejected the login (after 3 identical rejections the startup stops retrying) | Fix the password, login or default database, then **restart the gateway** (or run *Refresh technical catalog* in `/admin`) |
| `source-permission-denied` | The login lacks `SELECT` (or metadata visibility) on an included schema; startup stops retrying after 3 rejections | [Grant it](operations.md#read-only-sql-login), then **restart** or *Refresh technical catalog* |
| `catalog-missing` | There is no active catalog and `Catalog:BootstrapMode` does not allow creating one | Use a mode that imports (`ImportIfChanged`, `ImportIfEmpty`) and make the source reachable; startup does not retry this by itself, so **restart** |
| `catalog-invalid` | The catalog or overlay failed validation | Read the warnings in `/admin` → *Catalog*; fix the overlay and **restart** (startup does not retry it by itself) or upload the corrected overlay; *Recover last valid revision* only helps when the active revision is corrupt |

If `Admin:BootstrapToken` is set, the `/admin` dashboard has **Test source connection**: it introspects once and reports a result
code only.

## A client gets an error

| Response | Cause and action |
| --- | --- |
| `401` + `WWW-Authenticate: Bearer` | No, expired or revoked token. Re-authorize ([OAuth setup](oauth-setup.md)). Tokens are accepted only in the `Authorization` header. |
| `400 odata.invalidQueryOption` | An OData system query option has an empty, missing or blank value (for example `$filter=`, `$select=%20`, bare `$count`) or is outside the profile. Nothing is silently ignored. |
| `404` on `/connect/*` or `/.well-known/*` | `Hosting:PublicBaseUrl` is not set: OAuth is disabled |
| `429` | Rate limit (per client address) or the registration cap. Behind a proxy set `Hosting:TrustedProxies`, otherwise everyone shares one bucket. |
| `503 gateway.notReady` + `Retry-After` | Not ready: see the reason above |
| `503 execution.busy` | `Query:MaxConcurrentQueries` and the queue are full; retry shortly or raise the limits with care |
| `503 execution.sourceSchemaChanged` | A table or column the catalog lists no longer exists. Refresh the catalog in `/admin` |
| `503 execution.sourceUnavailable` / `504 execution.timeout` | SQL Server down, slow or blocked; `Query:TimeoutSeconds` |
| `503 gateway.storeUnavailable` | The control store could not be written (often disk full); it recovers when space returns |
| `413 request.tooLarge` | The request exceeds the body limit |
| `422` with `errors[].code` | The query is invalid: the code and JSON pointer say where. `cqm.typeUnknown` means a selected/filtered/joined column has an `unknown` type (`xml`, `sql_variant`, `hierarchyid`, spatial or unmapped) and cannot be used. `cqm.*` codes are described in [the CQM contract](../cqm.md). `POST /api/v1/query/validate` checks a query without running it. |
| `execution.resultTooLarge` | One row exceeds `Query:MaxResultBytes` |
| MCP browser client blocked | Add its origin to `Mcp:AllowedOrigins`; the default allows none |

## Backoffice

| Symptom | Cause |
| --- | --- |
| `/admin` is `404` | `Admin:BootstrapToken` is empty: the backoffice is off |
| Sign-in fails with the right token | Rate limited (see `429`), or the process restarted with another token. Every failed attempt is logged with the client address. |
| Signed out after 30 minutes | By design; sessions cannot be extended |
| Overlay upload rejected | The message lists every problem with a code and pointer; `merge.catalogVersionMismatch` means `catalogVersion` differs from the introspected catalog |

## Logs

Raising `Logging:LogLevel:Default` is safe; the log floor keeps framework categories at Warning. Look for the structured
events: *Gateway is ready with catalog revision N*, *Control store is migrated…*, *The control store cannot start: <reason>. Fix the deployment …* (it retries by itself; the reason is the same string as in `/health/ready`),
*Source …*. A first start on an empty directory logs no error-level entry.

## Still stuck

Collect: the version (`/admin` or the archive name), `/health/ready` output, the first screenful of the startup log, and
`GET /health/live`. Do **not** send connection strings, tokens, the key file or the database.
