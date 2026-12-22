#!/usr/bin/env bash
# Clean-install smoke test of a release archive (Linux x64 .tar.gz) against a real SQL Server:
#   1 install  : extract, start with environment configuration, readiness, anonymous refusal, backoffice sign-in, approval
#                token, OAuth client registration + PKCE, data calls on the JSON API, OData and MCP, revocation
#   2 restart  : same install and data directory; tokens issued before still work, the revoked one is still refused
#   3 upgrade  : a second extraction of the archive (the "new version") started on the existing data directory
#   4 restore  : the data directory copied to another install directory (another host): same state
#   5 no keys  : the same copy without its key file must refuse to serve (readiness names the key mismatch), and recover
#                without a restart when the key file is put back
#
#   SMOKE_SOURCE_CONNECTION_STRING="Server=...;Database=GatewaySample;User Id=gateway_reader;Password=...;..." \
#     eng/smoke-artifact.sh artifacts/release/thesqlodatamcp-<version>-linux-x64.tar.gz
#
# The database must have been created with deploy/sample/sample-database.sql. Only processes started here are stopped.
set -euo pipefail
cd "$(dirname "$0")/.."
root="$(pwd)"
archive="$(realpath "${1:?usage: smoke-artifact.sh <archive.tar.gz>}")"
: "${SMOKE_SOURCE_CONNECTION_STRING:?set SMOKE_SOURCE_CONNECTION_STRING to the read-only login on the sample database}"

work="$(mktemp -d "${TMPDIR:-/tmp}/thesqlodatamcp-smoke.XXXXXX")"
pids=()
cleanup() {
  for pid in "${pids[@]:-}"; do
    [[ -n "${pid}" ]] && kill "${pid}" 2>/dev/null && wait "${pid}" 2>/dev/null || true
  done
  if [[ -z "${SMOKE_KEEP:-}" ]]; then rm -rf "${work}"; else echo "kept ${work}"; fi
}
trap cleanup EXIT

port="$(python3 -I -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1]); s.close()')"
base="http://127.0.0.1:${port}"
admin_token="$(python3 -I -c 'import secrets; print(secrets.token_urlsafe(48))')"
state="${work}/state.json"
current_pid=""

extract() { mkdir -p "$2" && tar -xzf "${archive}" -C "$2" --strip-components=1; }

start() { # start <install-dir> <data-dir> <log>
  (
    cd "$1"
    export ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="${base}"
    export DataSource__ConnectionString="${SMOKE_SOURCE_CONNECTION_STRING}"
    export DataSource__IncludedSchemas__0=sales DataSource__ExcludedObjects__0=sales.AuditLog
    export ControlStore__ConnectionString="Data Source=$2/gateway.db"
    export Catalog__BootstrapMarkdownPath=sample/catalog-overlay.md Catalog__RetrySeconds=2
    export Hosting__PublicBaseUrl="${base}" Admin__BootstrapToken="${admin_token}"
    export Features__JsonApi=true Features__OData=true Features__Mcp=true Features__HttpQueryMethod=true
    exec setsid ./thesqlodatamcp.sh
  ) > "$3" 2>&1 &
  current_pid=$!
  pids+=("${current_pid}")
}

stop() {
  kill "${current_pid}" 2>/dev/null || true
  wait "${current_pid}" 2>/dev/null || true
  # the launcher execs the app, so the pid is the app; make sure the port is free before the next start
  for _ in $(seq 1 50); do
    curl -s -o /dev/null --max-time 1 "${base}/health/live" || return 0
    sleep 0.2
  done
  echo "the gateway did not stop" >&2; return 1
}

ready_status() { curl -s -o /dev/null -w '%{http_code}' --max-time 5 "${base}/health/ready" || true; }

wait_ready() { # wait_ready <seconds>
  for _ in $(seq 1 "$1"); do
    [[ "$(ready_status)" == "200" ]] && return 0
    sleep 1
  done
  echo "not ready after $1 s: $(curl -s --max-time 5 "${base}/health/ready" || true)" >&2
  return 1
}

step() { echo; echo "=== $*"; }

step "1 install: clean extraction and first start"
extract "${archive}" "${work}/hostA"
for shipped in docs/capabilities.md docs/release-notes.md docs/security.md docs/odata.md docs/cqm.md docs/guides/install.md LICENSE THIRD-PARTY-NOTICES.md; do
  test -s "${work}/hostA/${shipped}" || { echo "FAIL: the archive does not ship ${shipped}"; exit 1; }
done
echo "ok: the archive ships the reference pages, the guides, the licence and the notices"
mkdir -p "${work}/dataA"
start "${work}/hostA" "${work}/dataA" "${work}/logA1.txt"
wait_ready 90
python3 -I eng/smoke_client.py full --base "${base}" --admin-token "${admin_token}" --state "${state}"
stop
ls "${work}/dataA" | sed 's/^/  data: /'
test -f "${work}/dataA/gateway.db.keys"

step "2 restart: same install, same data"
start "${work}/hostA" "${work}/dataA" "${work}/logA2.txt"
wait_ready 90
python3 -I eng/smoke_client.py resume --base "${base}" --state "${state}"
# Online backup while the gateway is running: SQLite's backup API (what `sqlite3 gateway.db ".backup ..."` uses) plus the key file.
mkdir -p "${work}/backup"
python3 -I - "${work}/dataA/gateway.db" "${work}/backup/gateway.db" <<'PY'
import sqlite3, sys
source = sqlite3.connect(f"file:{sys.argv[1]}?mode=ro", uri=True)
target = sqlite3.connect(sys.argv[2])
source.backup(target)
target.close(); source.close()
PY
cp "${work}/dataA/gateway.db.keys" "${work}/backup/gateway.db.keys"
cp "${state}" "${work}/state.backup.json"
echo "ok: online backup taken while the gateway was running"
stop

step "3 upgrade: new extraction of the archive on the existing data directory"
extract "${archive}" "${work}/hostA-upgraded"
start "${work}/hostA-upgraded" "${work}/dataA" "${work}/logA3.txt"
wait_ready 90
python3 -I eng/smoke_client.py resume --base "${base}" --state "${state}"
stop

step "4 restore: data directory copied to another host (control store, WAL files and key file)"
extract "${archive}" "${work}/hostB"
mkdir -p "${work}/dataB"
cp -a "${work}/dataA/." "${work}/dataB/"
start "${work}/hostB" "${work}/dataB" "${work}/logB1.txt"
wait_ready 90
python3 -I eng/smoke_client.py resume --base "${base}" --state "${state}"
stop

step "5 no keys: a restore without the key file must refuse to serve and must not create new keys"
mkdir -p "${work}/dataC"
# The copy comes from the host that issued the tokens now in the state file (a refresh token is single use).
cp -a "${work}/dataB/." "${work}/dataC/"
mv "${work}/dataC/gateway.db.keys" "${work}/keys.saved"
start "${work}/hostB" "${work}/dataC" "${work}/logC1.txt"
for _ in $(seq 1 60); do # the 503 appears once the listener is up; a cold start can take longer than a fixed sleep
  [[ "$(ready_status)" == "503" ]] && break
  sleep 1
done
body="$(curl -s --max-time 5 "${base}/health/ready" || true)"
echo "ready answer without keys: ${body}"
[[ "$(ready_status)" == "503" ]] || { echo "FAIL: readiness must be 503 without the key file" >&2; exit 1; }
grep -q "security-key-mismatch" <<<"${body}" || { echo "FAIL: readiness must name security-key-mismatch" >&2; exit 1; }
[[ ! -e "${work}/dataC/gateway.db.keys" ]] || { echo "FAIL: new keys were created" >&2; exit 1; }
echo "ok: refused, no new key file"
cp "${work}/keys.saved" "${work}/dataC/gateway.db.keys"
wait_ready 90
echo "ok: recovered without a restart once the key file was back"
python3 -I eng/smoke_client.py resume --base "${base}" --state "${state}"
stop

step "6 restore from the online backup (control store written by the backup API, no -wal/-shm files)"
extract "${archive}" "${work}/hostD"
mkdir -p "${work}/dataD"
cp -a "${work}/backup/." "${work}/dataD/"
ls "${work}/dataD" | sed 's/^/  backup: /'
start "${work}/hostD" "${work}/dataD" "${work}/logD1.txt"
wait_ready 90
python3 -I eng/smoke_client.py resume --base "${base}" --state "${work}/state.backup.json"
stop

step "logs must not contain secrets"
if grep -rqF "${admin_token}" "${work}"/log*.txt; then echo "FAIL: the admin token is in a log" >&2; exit 1; fi
if grep -rqF "$(sed -n 's/.*Password=\([^;]*\).*/\1/p' <<<"${SMOKE_SOURCE_CONNECTION_STRING}")" "${work}"/log*.txt; then echo "FAIL: the database password is in a log" >&2; exit 1; fi
if grep -rqF "$(python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1]))["live"]["access"])' "${state}")" "${work}"/log*.txt; then echo "FAIL: an access token is in a log" >&2; exit 1; fi
echo "ok: no admin token, database password or access token in any log"
# The no-key phase (step 5) is expected to log a blocked store; every other log must hold no error or critical entry.
if grep -qE "^(fail|crit):" "${work}"/logA1.txt "${work}"/logA2.txt "${work}"/logA3.txt "${work}"/logB1.txt "${work}"/logD1.txt; then
  echo "FAIL: an error was logged during a healthy run:" >&2
  grep -hE -A3 "^(fail|crit):" "${work}"/logA1.txt "${work}"/logA2.txt "${work}"/logA3.txt "${work}"/logB1.txt "${work}"/logD1.txt | head -20 >&2
  exit 1
fi
echo "ok: no error-level entry in the logs of the healthy runs"

echo
echo "SMOKE PASSED for $(basename "${archive}")"
