#!/usr/bin/env bash
# Creates the sample database once, from inside the sample SQL Server compose profile. Idempotent: when the database
# already exists it does nothing, and any real error fails the container so it is visible in `docker compose ps`.
set -euo pipefail
sqlcmd=/opt/mssql-tools18/bin/sqlcmd
server="${SAMPLE_SQL_SERVER:-sample-sql}"

exists="$("${sqlcmd}" -C -h -1 -W -S "${server}" -U sa -P "${SAMPLE_SA_PASSWORD}" \
  -Q "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.databases WHERE name = N'GatewaySample'")"
if [[ "${exists//[[:space:]]/}" != "0" ]]; then
  echo "sample database GatewaySample already exists: nothing to do"
  exit 0
fi

"${sqlcmd}" -C -b -S "${server}" -U sa -P "${SAMPLE_SA_PASSWORD}" -i /sample/sample-database.sql \
  -v SampleDatabase=GatewaySample ReaderLogin=gateway_reader ReaderPassword="${SAMPLE_READER_PASSWORD}"
echo "sample database GatewaySample created; read-only login: gateway_reader"
