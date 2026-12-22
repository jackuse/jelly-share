#!/usr/bin/env bash
# Run the .NET 10 SDK in a podman container against this repo (no local SDK needed).
# The host's network, so the contract recorder reaches the test servers on localhost, and every JELLYSHARE_* variable.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
podman volume exists jellyshare-nuget || podman volume create jellyshare-nuget >/dev/null
exec podman run --rm --network host -v "$ROOT:/repo:Z" -v jellyshare-nuget:/root/.nuget -w /repo \
  --env 'JELLYSHARE_*' -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 mcr.microsoft.com/dotnet/sdk:10.0 dotnet "$@"
