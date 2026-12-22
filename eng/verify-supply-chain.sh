#!/usr/bin/env bash
# Supply-chain gate: every project (solution and spikes) must restore with NuGet audit on (a finding is an error), and
# no direct or transitive package may carry a known vulnerability. Needs network access to nuget.org.
set -euo pipefail
cd "$(dirname "$0")/.."

projects=(
  thesqlodatamcp.slnx
  spikes/platform/catalog-validation/CatalogValidation.ApiSpike.csproj
  spikes/platform/openiddict/OpenIddict.ApiSpike.csproj
  spikes/platform/sqlserver-tests/SqlServerTests.ApiSpike.csproj
  spikes/mcp-sdk/McpSdkSpike.csproj
  spikes/odata-runtime-edm/src/ODataRuntimeEdmSpike.csproj
  spikes/odata-runtime-edm/test/ODataRuntimeEdmSpike.Tests.csproj
)

status=0
for project in "${projects[@]}"; do
  echo "== restore ${project}"
  dotnet restore "${project}" --force-evaluate -v:q || status=1
done

echo "== vulnerable packages (direct and transitive)"
report="$(dotnet list thesqlodatamcp.slnx package --vulnerable --include-transitive 2>&1)"
if grep -q "has the following vulnerable packages" <<<"${report}"; then
  echo "${report}"
  status=1
else
  echo "none"
fi

echo "== deprecated packages (informational)"
dotnet list thesqlodatamcp.slnx package --deprecated 2>&1 | grep -E "^\s+>" || echo "none"

exit "${status}"
