# Guides

Operator guides for the v1 gateway. Each states what was verified and what only the owner can verify.

| Guide | Read it when you |
| --- | --- |
| [Install](install.md) | set up the gateway with Docker Compose, the Linux archive or the Windows archive, behind a TLS reverse proxy |
| [OAuth setup](oauth-setup.md) | connect an MCP, OData or JSON client and manage approval tokens, clients and revocation |
| [Catalog authoring](catalog-authoring.md) | decide what is exposed and describe it for AI clients (schemas, exclusions, Markdown and YAML overlay) |
| [Backup and restore](backup-restore.md) | protect the control store, move it to another host, or recover from a lost key file |
| [Upgrade](upgrade.md) | move to a new version and roll back |
| [Operations](operations.md) | provision the read-only SQL login, tune limits, read logs, size and monitor the process |
| [Troubleshooting](troubleshooting.md) | start from a symptom, a readiness reason or an error code |

Paths under `deploy/`, `docs/decisions/` and `docs/backlog.md` are named in code spans because they exist only in the
source repository; the archives ship only the guides, the security model, the OData profile, the CQM document, the
capability reference and the release notes. Repository-only scripts such as `eng/smoke-artifact.sh` are not in the archives.

Related: [security model](../security.md), [OData profile](../odata.md), [Canonical Query Model](../cqm.md).
