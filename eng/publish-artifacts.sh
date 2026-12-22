#!/usr/bin/env bash
# Builds the self-contained release archives (Linux x64 .tar.gz, Windows x64 .zip) and SHA256SUMS.
#
#   eng/publish-artifacts.sh [version] [output-directory]
#
# version defaults to 0.0.0-local; output defaults to artifacts/release. The archives hold the published application
# (the .NET runtime is bundled, nothing to install except OS libraries: see docs/guides/install.md), launcher scripts, the
# sample deployment, the guides, the capability and release-notes pages, LICENSE and THIRD-PARTY-NOTICES. Needs network access to nuget.org on the first run.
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

# The output directory is recreated: refuse one that holds anything but an earlier run of this script.
if [[ -e "${out}" ]]; then
  if [[ "${out}" == "/" || "${out}" == "${root}" || "${out}" == "${HOME}" ]]; then
    echo "refusing to use ${out} as the output directory" >&2
    exit 2
  fi
  while IFS= read -r entry; do
    case "${entry}" in
      SHA256SUMS | stage | thesqlodatamcp-*.tar.gz | thesqlodatamcp-*.zip) ;;
      *)
        echo "${out} holds '${entry}', which this script did not write: choose an empty or new directory" >&2
        exit 2
        ;;
    esac
  done < <(ls -A "${out}")
fi
rm -rf "${out}"
mkdir -p "${out}/stage"

# The runtime notices of the packs the self-contained output actually bundles (version read from the published deps.json).
runtime_notice() { # runtime_notice <stage> <rid> <NETCore|AspNetCore> <destination>
  local stage="$1" rid="$2" pack="$3" destination="$4" version file
  version="$(grep -o "runtimepack.Microsoft.${pack}.App.Runtime.${rid}/[0-9][0-9A-Za-z.+-]*" "${stage}/TheSqlODataMcp.Web.deps.json" | head -n1 | sed 's#.*/##' || true)"
  file="${NUGET_PACKAGES:-${HOME}/.nuget/packages}/microsoft.$(tr 'A-Z' 'a-z' <<<"${pack}").app.runtime.${rid}/${version}/THIRD-PARTY-NOTICES.TXT"
  if [[ -z "${version}" || ! -f "${file}" ]]; then
    echo "runtime notices for ${pack} ${rid} not found (${file}): they must ship with the archive" >&2
    exit 1
  fi
  cp "${file}" "${destination}"
}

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
  cp docs/security.md docs/odata.md docs/cqm.md docs/capabilities.md docs/release-notes.md "${stage}/docs/"
  cp LICENSE THIRD-PARTY-NOTICES.md "${stage}/"
  runtime_notice "${stage}" "${rid}" NETCore "${stage}/DOTNET-RUNTIME-THIRD-PARTY-NOTICES.TXT"
  runtime_notice "${stage}" "${rid}" AspNetCore "${stage}/ASPNETCORE-RUNTIME-THIRD-PARTY-NOTICES.TXT"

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
