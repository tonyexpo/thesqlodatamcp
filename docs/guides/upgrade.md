# Upgrade

Upgrades replace the program; the control store migrates itself. v1 runs one instance, so an upgrade is a short restart.

## Procedure

1. Read the release notes for the version you are moving to (changes to configuration, endpoints or limits).
2. **Back up** the control store and key file ([backup guide](backup-restore.md)).
3. Stop the gateway.
4. Replace the program:
   - **Archive**: extract the new archive to a new directory (`/opt/thesqlodatamcp-<version>`), keep configuration and the
     data directory where they are, repoint the service (`WorkingDirectory`, `ExecStart`).
   - **Docker**: `git pull` (or fetch the new image), `docker compose build --pull`, `docker compose up -d`. The data volume is
     reused.
5. Start. The new version applies pending control-store migrations once, under a lock, then serves.
6. Check: `/health/ready` is `200`, `/admin` shows the expected catalog revision, and a client you authorized before the
   upgrade still works (tokens and revocations persist across versions).

The repository-only `eng/smoke-artifact.sh` (not shipped in the archive) rehearses steps 3 to 6 against a real SQL Server
with the same archive extracted twice (a *same-version* upgrade). It cannot prove a *version-to-version* upgrade until a
second release exists: rehearse that on a copy of your backup before the production upgrade.

## Compatibility rules

| Rule | Consequence |
| --- | --- |
| Migrations only move forward | A store written by a newer gateway is refused with readiness reason `control-store-newer-than-binary` and is never modified. |
| Configuration typos are errors | A misspelled top-level section or key stops startup with exit code 78 and a message naming it. Read it, fix it, start again. |
| The catalog is re-validated | After an upgrade the active revision is loaded and validated; a refresh re-introspects the source. |

## Roll back

A rolled-back program cannot open a store a newer version migrated. To go back:

1. Stop the gateway.
2. Restore the **pre-upgrade backup** of the store and key file.
3. Start the previous program.

State created after the backup (new clients, tokens, revisions) is lost; clients authorize again. If the new version has
not started yet, simply start the old program: nothing was migrated.

## Source database changes

An upgrade of the gateway does not change the SQL Server database. If you also change the schema, refresh the catalog in
`/admin` afterwards ([catalog authoring](catalog-authoring.md#when-the-schema-changes)).
