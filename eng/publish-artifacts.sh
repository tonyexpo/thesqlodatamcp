#!/usr/bin/env bash
# Builds the self-contained release archives (Linux x64 .tar.gz, Windows x64 .zip) and SHA256SUMS.
#
#   eng/publish-artifacts.sh [version] [output-directory]
#
# version defaults to 0.0.0-local; output defaults to artifacts/release. The archives hold the published application
# (the .NET runtime is bundled, nothing to install except OS libraries: see docs/guides/install.md), launcher scripts, the
# sample deployment, the guides, LICENSE and THIRD-PARTY-NOTICES. Needs network access to nuget.org on the first run.
set -euo pipefail
cd "$(dirname "$0")/.."
root="$(pwd)"

version="${1:-0.0.0-local}"
out="$(realpath -m "${2:-${root}/artifacts/release}")"
rids=(linux-x64 win-x64)

if [[ ! "${version}" =~ ^[0-9A-Za-z.+-]+$ ]]; then
  echo "invalid version '${version}'" >&2
  exit 2
fi

rm -rf "${out}"
mkdir -p "${out}/stage"

runtime_notices="$(ls ~/.nuget/packages/microsoft.netcore.app.runtime.linux-x64/*/THIRD-PARTY-NOTICES.TXT 2>/dev/null | sort | tail -n1 || true)"

for rid in "${rids[@]}"; do
  name="thesqlodatamcp-${version}-${rid}"
  stage="${out}/stage/${name}"
  echo "== publish ${rid}"
  dotnet publish src/TheSqlODataMcp.Web/TheSqlODataMcp.Web.csproj \
    -c Release -r "${rid}" --self-contained true \
    -p:Version="${version}" -p:DebugType=embedded -p:ContinuousIntegrationBuild=true \
    -o "${stage}" -v:q -nologo

  cp -r deploy/sample "${stage}/sample"
  mkdir -p "${stage}/docs"
  cp -r docs/guides "${stage}/docs/guides"
  cp docs/security.md docs/odata.md docs/cqm.md "${stage}/docs/"
  cp LICENSE THIRD-PARTY-NOTICES.md "${stage}/"
  if [[ -n "${runtime_notices}" ]]; then
    cp "${runtime_notices}" "${stage}/DOTNET-RUNTIME-THIRD-PARTY-NOTICES.TXT"
  fi

  if [[ "${rid}" == win-* ]]; then
    cp deploy/windows/thesqlodatamcp.cmd "${stage}/"
    cp deploy/windows/install-service-example.ps1 "${stage}/"
  else
    cp deploy/systemd/thesqlodatamcp.sh "${stage}/"
    cp deploy/systemd/thesqlodatamcp.service "${stage}/"
    chmod +x "${stage}/thesqlodatamcp.sh" "${stage}/TheSqlODataMcp.Web"
  fi
  mkdir -p "${stage}/data"
  : > "${stage}/data/.keep"
  # Fixed timestamps, so the archive depends on content only.
  find "${stage}" -exec touch -h -d '2024-01-01 00:00:00 UTC' {} +
done

cd "${out}/stage"
# Deterministic archives: sorted names, fixed owner and modification time.
export TZ=UTC
for rid in "${rids[@]}"; do
  name="thesqlodatamcp-${version}-${rid}"
  if [[ "${rid}" == win-* ]]; then
    (cd "${name}" && find . -type f -print | LC_ALL=C sort | sed 's|^\./||' | TZ=UTC zip -X -q -@ "../../${name}.zip")
  else
    tar --sort=name --owner=0 --group=0 --numeric-owner --mtime='2024-01-01 00:00Z' -czf "../${name}.tar.gz" "${name}"
  fi
done
cd "${out}"
sha256sum ./*.tar.gz ./*.zip | sed 's| \./| |' > SHA256SUMS
rm -rf stage
echo "== artifacts"
ls -l "${out}"
cat "${out}/SHA256SUMS"
