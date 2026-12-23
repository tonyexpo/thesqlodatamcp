# Backup and restore

The gateway keeps no reporting data: SQL Server stays the system of record and is backed up by whoever runs it. What the
gateway owns is the **control store**: OAuth clients and grants, signing keys, approval tokens (hashed), catalog revisions
and the uploaded overlay, and the admin audit.

## What to back up

| Item | Where | Why |
| --- | --- | --- |
| Control store | `ControlStore:ConnectionString` file, for example `gateway.db` | All state above. SQLite runs in WAL mode: a cold copy needs `gateway.db-wal` and `gateway.db-shm` too. |
| Master key | `gateway.db.keys` next to the store, **or** `Security:MasterKey` in your secret store | Everything sensitive in the store is encrypted with a key derived from it. **A database without its key is unreadable by design.** |
| Your configuration | environment file, `appsettings.Production.json`, overlay files | Not in the store. Secrets belong in your secret manager. |

`gateway.db.lock` is a runtime lock and is not backed up. Treat a backup that holds the store **and** the key file together
as secret as the gateway itself: encrypt it at rest and restrict access. Keeping `Security:MasterKey` in a secret store and
only the database in backups separates the two. Generate a value with `openssl rand -base64 48`; a store that already
holds state encrypted with `gateway.db.keys` can switch only to the **same** key (the file holds it base64-encoded), a
fresh random value gives `security-key-mismatch`.

## Take a backup

**Online, while the gateway runs** (SQLite's backup API; safe with writers active):

```bash
sqlite3 /var/lib/thesqlodatamcp/gateway.db ".backup '/backups/gateway-$(date +%F).db'"
cp /var/lib/thesqlodatamcp/gateway.db.keys /backups/gateway-$(date +%F).db.keys
```

No `sqlite3` binary? Python does the same: `sqlite3.connect(src).backup(sqlite3.connect(dst))`. This is the procedure
the repository-only `eng/smoke-artifact.sh` exercises (not shipped in the archive).

**Docker Compose:** the control store lives in the `gateway-data` volume (named `<project>_gateway-data`, here
`thesqlodatamcp_gateway-data`) and the gateway image has no `sqlite3`, so take a **cold** copy with a throwaway container:

```bash
docker compose stop gateway
docker run --rm -v thesqlodatamcp_gateway-data:/data:ro -v "$PWD/backups":/backup alpine \
  sh -c 'cp -a /data/. /backup/gateway-data-$(date +%F)/'
docker compose start gateway
```

To restore, stop the gateway, empty the volume's `gateway.db*` files, copy the backup back the same way (`cp -a` keeps the
owner; a copy made another way needs `chown -R 1654:1654 /data`, the image user) and start it. The same cold copy works
for moving the deployment to another Docker host.

**Cold, with the gateway stopped:** copy `gateway.db`, `gateway.db-wal`, `gateway.db-shm` and the key file together.
Never copy only `gateway.db` while the process runs.

Back up daily and before every upgrade. Losing a few hours of state is not a disaster: OAuth clients whose grants are
missing simply authorize again; the catalog is rebuilt from the source and your overlay.

## Restore, on this host or another

1. Install the same or a **newer** version ([install](install.md)); a store written by a newer gateway is refused.
2. Stop the gateway. Put the files in the data directory with the names the configuration expects: `gateway.db` and
   `gateway.db.keys` (or set `Security:MasterKey`). **Delete any `gateway.db-wal` and `gateway.db-shm` already in that
   directory** (restoring into a live data directory, a rollback, or a cold copy that you replace): a leftover log from
   the old database would be replayed onto the restored file. On Linux use owner-only permissions (`0600`; the gateway
   tightens them at start); on Windows restrict the directory to the service account. **Give the files to the service
   account** (`chown thesqlodatamcp:thesqlodatamcp`): files restored as root cannot be opened by the service and readiness
   stays `control-store-unavailable`.
3. Use the **same `Hosting:PublicBaseUrl`**. Tokens are bound to the issuer URL; behind a new URL every client must
   authorize again.
4. Start. `GET /health/ready` returns `200` once the store is migrated, the keys are loaded and the source is reachable.

### What a restore keeps

Verified by the repository-only `eng/smoke-artifact.sh` against a real SQL Server, on a restore of a cold copy and of an
online backup (not shipped in the archive):

| State | After the restore |
| --- | --- |
| An access token issued before the backup | Still accepted |
| A refresh token issued before the backup | Still redeemable once |
| A token revoked before the backup | Still refused |
| The registered client | Present |
| The catalog revision and overlay | Active, data served |

## The key file is missing or wrong

Readiness stays `503` with reason `security-key-mismatch`, nothing is served, and **the gateway never creates new keys
over an existing encrypted store**. Put the correct `gateway.db.keys` back (or fix `Security:MasterKey`): it recovers
**without a restart** within the retry interval (`Catalog:RetrySeconds`, 30 s by default).

If the key is truly lost the encrypted state cannot be recovered. Start from a new data directory: clients register and
authorize again, the catalog is rebuilt from the source and the bootstrap overlay. v1 has no master-key rotation.

## Rehearse it

Do a restore on a spare host before you need it: copy a backup, start the gateway against it, call `/health/ready`, then run
`eng/smoke_client.py resume` (source repository only) with a state file from before the backup, or simply connect a client
you authorized earlier. The owner's checklist for this is in the backlog (`docs/backlog.md`).
