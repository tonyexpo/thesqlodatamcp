# Install

The gateway is one ASP.NET Core process that reads one SQL Server database through a read-only login and keeps its own
state (OAuth clients, signing keys, catalog revisions, audit) in a local SQLite file. v1 runs **one instance per control
store**.

## Before you start

| You need | Notes |
| --- | --- |
| SQL Server reachable from the gateway | A login that can only `SELECT` the schemas you expose: [operations guide](operations.md#read-only-sql-login). Never `sa`, never a login that can write. |
| A public https URL | `Hosting:PublicBaseUrl`. OAuth links, token audiences and the consent page are bound to it. TLS terminates in a reverse proxy in front of the gateway. Use only ASCII characters in the URL; for an internationalized host name use its punycode (`xn--…`) form. |
| An admin bootstrap token | 32 to 512 random characters; signs you in to `/admin`. `openssl rand -base64 48`. Keep it in a secret store. |
| A local disk for the control store | Not a network share without working file locks. Back it up: [backup guide](backup-restore.md). |

Choose one install path:

| Path | Best for | Verified in development |
| --- | --- | --- |
| [Docker Compose](#docker-compose) | A Linux host with Docker | Compose file validated (`docker compose config`); image build and run are owner UAT (no Docker daemon was available in the cloud delivery session). |
| [Linux archive](#linux-archive-systemd) | A Linux host without containers | Clean install, restart, same-version upgrade (the archive extracted twice), restore and key-loss recovery against real SQL Server, rehearsed by `eng/smoke-artifact.sh` in the source repository (not shipped in the archive). A version-to-version upgrade is owner UAT. |
| [Windows archive](#windows-archive) | A Windows Server host | Archive builds and contains the Windows runtime; **not executed** in development. Owner UAT. |

## Docker Compose

```bash
cd deploy
cp .env.example .env && chmod 600 .env     # fill in PUBLIC_BASE_URL, ADMIN_BOOTSTRAP_TOKEN, SOURCE_CONNECTION_STRING (leave SAMPLE_* empty)
docker compose up -d --build
docker compose ps                           # the gateway reports healthy once /health/live answers
curl -s http://127.0.0.1:8080/health/ready
```

What the Compose file does for you: runs the image as the unprivileged user with a read-only root file system and no
capabilities, publishes the port on loopback only (the reverse proxy is the public side), keeps the control store in the
`gateway-data` volume, and enables the JSON API, OData and MCP adapters.

**The Compose file ships configured for the sample** (`sales` schema, `sales.AuditLog` excluded, the sample overlay baked
into the image). For your own database change **both** things, or the gateway stays not ready with `catalog-invalid`
because the sample overlay names entities your schema does not have:

1. edit the `DataSource__IncludedSchemas__N` / `DataSource__ExcludedObjects__N` lines to your schemas;
2. mount your overlay and point the bootstrap path at it: add `./catalog/overlay.md:/catalog/overlay.md:ro` under
   `volumes:` and set `Catalog__BootstrapMarkdownPath: /catalog/overlay.md` ([author it](catalog-authoring.md)).

A bind-mounted data directory must be writable by the image user (`chown 1654 ./data` or the UID the image reports in
`APP_UID`); a named volume needs nothing.

**Try it with sample data first.** `docker compose --profile sample up -d --build` also starts a throwaway SQL Server and
creates the sample database (`GatewaySample`, schema `sales`, read-only login `gateway_reader`). Set
`SAMPLE_SA_PASSWORD` and `SAMPLE_READER_PASSWORD` in `.env` (strong passwords; if you run `sample-database.sql` manually
with `sqlcmd`, double any single quote in `ReaderPassword`), and point `SOURCE_CONNECTION_STRING` at
`Server=sample-sql,1433;Database=GatewaySample;User Id=gateway_reader;Password=<SAMPLE_READER_PASSWORD>;Encrypt=True;TrustServerCertificate=True`.
The sample is for evaluation only: its SQL Server is not hardened and its data is invented.

## Linux archive (systemd)

1. Download `thesqlodatamcp-<version>-linux-x64.tar.gz` and `SHA256SUMS`; verify: `sha256sum -c --ignore-missing SHA256SUMS`.
2. Install the OS libraries the self-contained runtime needs: OpenSSL 3 (`libssl3`) and ICU (`libicu`). On a host
   without ICU set `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` in the environment file (culture-aware sorting is not
   used by the gateway; SQL Server does the sorting).
3. Extract and create the service account and directories:

   ```bash
   sudo mkdir -p /opt/thesqlodatamcp /etc/thesqlodatamcp
   sudo tar -xzf thesqlodatamcp-<version>-linux-x64.tar.gz -C /opt/thesqlodatamcp --strip-components=1
   sudo useradd --system --home-dir /var/lib/thesqlodatamcp --shell /usr/sbin/nologin thesqlodatamcp
   sudo install -d -o thesqlodatamcp -g thesqlodatamcp -m 0700 /var/lib/thesqlodatamcp
   ```

4. Write `/etc/thesqlodatamcp/gateway.env` (mode `0600`, owner root). Environment variables use `__` for nesting and
   `__0`, `__1` for lists:

   ```ini
   Hosting__PublicBaseUrl=https://gateway.example.com
   Hosting__TrustForwardedHeaders=true
   Hosting__TrustedProxies__0=127.0.0.1
   Admin__BootstrapToken=<generated secret>
   DataSource__ConnectionString=Server=sql.internal,1433;Database=Sales;User Id=gateway_reader;Password=<secret>;Encrypt=True
   DataSource__IncludedSchemas__0=sales
   Catalog__BootstrapMarkdownPath=/etc/thesqlodatamcp/overlay.md
   Features__JsonApi=true
   Features__OData=true
   Features__Mcp=true
   Features__HttpQueryMethod=true
   ```

   Create the overlay file named by `Catalog__BootstrapMarkdownPath` **before** starting the gateway (a missing path is a
   configuration error). For a first look, copy the archive's `sample/catalog-overlay.md` to
   `/etc/thesqlodatamcp/overlay.md` only if it matches your schema; otherwise author your overlay first
   ([catalog authoring](catalog-authoring.md)) or omit the `Catalog__BootstrapMarkdownPath` line until it exists.

5. Install the unit (`thesqlodatamcp.service` is in the archive), then `systemctl daemon-reload && systemctl enable --now thesqlodatamcp`.
   A configuration error exits with code 78 and the unit does not restart-loop on it: read `journalctl -u thesqlodatamcp`.
   (Docker Compose has no per-exit-code rule: with `restart: unless-stopped` a bad configuration shows as `Restarting (78)` in
   `docker compose ps`; read `docker compose logs gateway` for the message that names the setting.)

On Linux the environment file (`0600`, root) is the secret store; keep the shipped `appsettings.json` free of secrets. On
Windows, where there is no equivalent file, put the secrets in machine-level environment variables or in
`appsettings.Production.json` restricted to the service account. `Catalog__BootstrapMarkdownPath` must name a file that
exists: author your overlay first ([catalog authoring](catalog-authoring.md)) or point it at a copy of
`sample/catalog-overlay.md` to try the gateway (the sample overlay only matches the sample's `sales` entities).

## Windows archive

1. Extract `thesqlodatamcp-<version>-win-x64.zip` to `C:\thesqlodatamcp` and verify the SHA-256 against `SHA256SUMS`.
2. Create `C:\thesqlodatamcp\data` and give the service account modify rights on it only.
3. Set the same settings as the Linux list above (machine-level environment variables for the service account, or
   `appsettings.Production.json` restricted with `icacls`), **plus the two that the Linux unit file provides**:
   `ControlStore__ConnectionString=Data Source=C:\thesqlodatamcp\data\gateway.db` and
   `ASPNETCORE_URLS=http://127.0.0.1:8080`. Without the control-store setting the gateway exits with code 78. Use
   Windows paths for `Catalog__BootstrapMarkdownPath`.
4. Run `thesqlodatamcp.cmd` once in a console to see the first start, then register it with a service wrapper that sets the
   working directory and environment (`install-service-example.ps1` documents the NSSM steps). The gateway is a console
   application: `sc.exe create` on the executable alone does not work.

## Reverse proxy and TLS

The gateway speaks plain http; terminate TLS in front of it and forward `X-Forwarded-For`, `-Proto` and `-Host`. Only the
proxies you list in `Hosting:TrustedProxies` or `Hosting:TrustedNetworks` may set those headers; without them every caller
shares one rate-limit bucket. MCP uses streamed responses, so disable response buffering.

```caddyfile
gateway.example.com {
    reverse_proxy 127.0.0.1:8080
}
```

```nginx
location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_http_version 1.1;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $remote_addr;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_buffering off;
    proxy_read_timeout 120s;
}
```

## First start checks

| Check | Expect |
| --- | --- |
| `GET /health/live` | `200` as soon as the process is up |
| `GET /health/ready` | `200 {"status":"ready","entities":N,...}`; otherwise `503` with a `reason`: [troubleshooting](troubleshooting.md#readiness-reasons) |
| `GET /api/v1/catalog` without a token | `401` with `WWW-Authenticate: Bearer` |
| `/admin` | the sign-in page (when `Admin:BootstrapToken` is set) |

The first start creates `gateway.db`, its `-wal`/`-shm` files, `gateway.db.lock` and **`gateway.db.keys`** (the master key
file; on Linux the gateway makes it owner-only (`0600`), on Windows it keeps the permissions it inherits from the data
directory, so restrict that directory to the service account as in step 2). Back all of them up together: [backup guide](backup-restore.md).

Next: [connect a client](oauth-setup.md) and [author the catalog](catalog-authoring.md).
