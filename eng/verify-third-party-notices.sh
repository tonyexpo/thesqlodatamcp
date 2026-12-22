#!/usr/bin/env bash
# Fails when THIRD-PARTY-NOTICES.md no longer matches the resolved NuGet graph (run after dotnet restore).
set -euo pipefail
cd "$(dirname "$0")/.."
exec python3 -I eng/third-party-notices.py --check
