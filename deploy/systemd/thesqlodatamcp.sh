#!/usr/bin/env sh
# Starts the gateway from the directory it is installed in, so appsettings.json, sample/ and data/ resolve.
set -eu
here="$(cd "$(dirname "$0")" && pwd)"
cd "$here"
exec ./TheSqlODataMcp.Web "$@"
