#!/usr/bin/env bash
# Creates the sample database once, from inside the sample SQL Server compose profile. Idempotent: when the database
# already exists it does nothing, and any real error fails the container so it is visible in `docker compose ps`.
set -euo pipefail
sqlcmd=/opt/mssql-tools18/bin/sqlcmd
server="${SAMPLE_SQL_SERVER:-sample-sql}"
for name in SAMPLE_SA_PASSWORD SAMPLE_READER_PASSWORD; do
  if [[ -z "${!name:-}" ]]; then
    echo "${name} is empty: set it in .env before starting the sample profile" >&2
    exit 2
  fi
done

# Done only when BOTH the database and the login exist: a run that failed between the two (for example a reader password
# that does not meet the SQL Server password policy) must be repaired by dropping the half-created database and retrying.
state="$("${sqlcmd}" -C -h -1 -W -S "${server}" -U sa -P "${SAMPLE_SA_PASSWORD}" \
  -Q "SET NOCOUNT ON; SELECT (SELECT COUNT(*) FROM sys.databases WHERE name = N'GatewaySample') * 10 + (SELECT COUNT(*) FROM sys.server_principals WHERE name = N'gateway_reader')")"
state="${state//[[:space:]]/}"
if [[ "${state}" == "11" ]]; then
  echo "sample database GatewaySample and login gateway_reader already exist: nothing to do"
  exit 0
fi
if [[ "${state}" != "0" ]]; then
  echo "found a half-created sample (state ${state}): dropping it to start again"
  "${sqlcmd}" -C -b -S "${server}" -U sa -P "${SAMPLE_SA_PASSWORD}" \
    -Q "IF DB_ID(N'GatewaySample') IS NOT NULL BEGIN ALTER DATABASE [GatewaySample] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [GatewaySample]; END; IF EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'gateway_reader') DROP LOGIN [gateway_reader];"
fi

# sqlcmd substitutes -v values textually into the SQL script; double single quotes so the password stays one literal.
reader_password_sql="${SAMPLE_READER_PASSWORD//\'/\'\'}"
"${sqlcmd}" -C -b -S "${server}" -U sa -P "${SAMPLE_SA_PASSWORD}" -i /sample/sample-database.sql \
  -v SampleDatabase=GatewaySample ReaderLogin=gateway_reader ReaderPassword="${reader_password_sql}"
echo "sample database GatewaySample created; read-only login: gateway_reader"
