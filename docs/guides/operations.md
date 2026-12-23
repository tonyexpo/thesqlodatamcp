# Operations

## Read-only SQL login

The gateway enforces "one parameterized `SELECT` per operation, identifiers from the catalog" in code, **and the operator
enforces read-only in the database**: the gateway never relies on its own code to keep a write from happening. Create a
dedicated login and grant it the least it needs.

```sql
-- as a database owner; sample/sample-database.sql in the archive (deploy/sample/sample-database.sql in the source repository) does exactly this
CREATE LOGIN [gateway_reader] WITH PASSWORD = N'<strong password>', DEFAULT_DATABASE = [Sales], CHECK_POLICY = ON;
USE [Sales];
CREATE USER [gateway_reader] FOR LOGIN [gateway_reader];
GRANT SELECT ON SCHEMA::sales TO [gateway_reader];   -- repeat for every schema in DataSource:IncludedSchemas
```

`db_datareader` also works and is what the least-privilege proof ran with, but it reads **every** table in the database,
including schemas the gateway does not expose. Schema-scoped `SELECT` is stricter, and the introspection works with it
(`SampleDeploymentSqlServerIntegrationTests` proves discovery, queries and denials under exactly that login). The
login must not own objects or hold `db_owner`, `ALTER`, `INSERT`, `UPDATE`, `DELETE` or `EXECUTE`.

Connection strings: `Encrypt=True` with a trusted certificate. `TrustServerCertificate=True` disables certificate checks and
is for evaluation only. Keep the string in an environment variable or secret store, never in a file that is committed.

## Configuration reference

Environment variable = key with `:` replaced by `__`; lists use `__0`, `__1`. Defaults are in `appsettings.json`.
Unknown sections and keys stop startup.

| Key | Default | Meaning |
| --- | --- | --- |
| `DataSource:ConnectionString` | — (required) | Read-only SQL Server login |
| `DataSource:IncludedSchemas` | — (required) | Schemas to discover; no default schema |
| `DataSource:ExcludedObjects` | none | `schema.object` entries to leave out |
| `DataSource:CommandTimeoutSeconds` | 30 | Introspection timeout (1–600) |
| `ControlStore:ConnectionString` | — (required) | `Data Source=<path>` of the SQLite file, on a local disk |
| `Security:MasterKey` | none | Base64 master secret (32–128 bytes); empty uses `<db>.keys` |
| `Catalog:BootstrapMarkdownPath`, `…YamlPath`, `…Mode` | none, none, `ImportIfChanged` | [Catalog authoring](catalog-authoring.md) |
| `Catalog:RetrySeconds` | 30 | Retry interval for source and control-store startup (1–3600) |
| `Query:TimeoutSeconds` | 60 | Per-query deadline (1–3600) |
| `Query:MaxRows` / `MaxPageSize` / `DefaultPageSize` | 10000 / 5000 / 100 | Row caps; `MaxRows` 1–1,000,000, `MaxPageSize` 1–5,000 (published CQM page limit), `DefaultPageSize` positive and ≤ `MaxPageSize` |
| `Query:MaxResultBytes` | 10485760 | Bytes buffered per query (1 KiB–1 GiB) |
| `Query:MaxConcurrentQueries` / `MaxQueuedQueries` | 8 / 64 | Execution permits (1–100) and bounded queue (0–1,000); more is refused as busy. Permits × `MaxResultBytes` must not exceed 1 GiB. |
| `Query:MaxJoins`, `MaxGroupByFields`, `MaxAggregates`, `MaxExpressionDepth` | 8, 12, 20, 20 | Structural limits: joins 0–8, groupBy 0–12 (published CQM maxima), aggregates 0–256, expression depth 1–31 (the fixed 64-level JSON boundary) |
| `OAuth:*` | 60 min, 30 days, 100 | [OAuth setup](oauth-setup.md) |
| `Admin:BootstrapToken` | empty (backoffice off) | 32–512 random characters |
| `Hosting:PublicBaseUrl` | empty (OAuth and data routes off) | ASCII https URL clients use (punycode for an IDN host) |
| `Hosting:TrustForwardedHeaders`, `TrustedProxies`, `TrustedNetworks`, `ForwardedHeaderLimit` | false, none, none, 1 | Trust `X-Forwarded-*` only from these |
| `Mcp:AllowedOrigins` | none | Browser origins allowed for MCP |
| `OData:PageSize` | 1000 | Rows per OData page; at most `min(Query:MaxPageSize, Query:MaxRows) - 1` (the adapter reads one probe row) |
| `Features:JsonApi`, `OData`, `Mcp`, `HttpQueryMethod` | all false | Adapters; switch on what you use |

Kestrel settings (`Kestrel:Endpoints`, limits) and `ASPNETCORE_URLS` are standard ASP.NET Core.

## Logs

Console only (stdout), one line per event: container logs, `journalctl -u thesqlodatamcp`, or the service wrapper's capture.
Logged: correlation id, protocol, query class, catalog revision, row count, duration, error code, readiness changes and
startup reasons. **Never logged:** tokens, authorization codes, approval or admin secrets, connection strings, filter
literals, returned data, Markdown ([security model](../security.md#logging-policy)). A log floor keeps framework categories
at Warning even if configuration asks for more, so raising `Logging:LogLevel:Default` for diagnosis is safe. Every failed
backoffice sign-in is logged with the client address.

A first start on an empty directory logs no error-level entries; if you see one, [troubleshoot](troubleshooting.md).

## Health, sizing and limits

| Endpoint | Use for |
| --- | --- |
| `GET /health/live` | Process liveness (container health check, systemd watchdog) |
| `GET /health/ready` | Load balancer and monitoring: `200` once startup finished, `503` with a `reason` while it has not or while the control store is unusable. It reflects **startup and control-store state, not a later SQL Server outage**: after startup a source outage shows as `503 execution.sourceUnavailable` on data calls (monitor those, or add your own SQL probe). |

- **One instance per control store**, on a local disk. A second instance on the same store is refused (`control-store-in-use`).
- Sizing is not benchmarked in v1. Start with 1 vCPU and 1 GiB (the container limit in `docker-compose.yml` in the archive, `deploy/docker-compose.yml` in the source repository) and watch
  memory: the bound that matters is `MaxConcurrentQueries × MaxResultBytes` of buffered results, capped at 1 GiB by validation.
- Disk: the control store stays small (clients, tokens, revisions); the audit keeps the newest events only.
- A full disk makes writing requests answer `503` with `Retry-After`; it recovers when space returns. Alert on disk space:
  readiness cannot see it without writing.
- Rate limits are per client address; configure trusted proxies so they are not shared by everyone.

## Secrets

| Secret | Where it belongs |
| --- | --- |
| SQL login password | Environment/secret store, in `DataSource__ConnectionString` |
| `Admin:BootstrapToken` | Secret store; rotate by changing it and restarting (backoffice sessions end) |
| Approval tokens | Shown once at creation; give them to the person, revoke when done |
| Master key | `gateway.db.keys` (owner-only on Linux; on Windows protect the data directory) or `Security:MasterKey` in the secret store |

## Supply chain

NuGet audit is on for every build; `THIRD-PARTY-NOTICES.md` lists what ships. Release archives carry a `SHA256SUMS`; verify
it before installing. `eng/verify-supply-chain.sh` in the source repository (not shipped in the archive) re-checks the
dependency graph for known vulnerabilities (needs nuget.org).
