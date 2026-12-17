#!/usr/bin/env bash
# Run the .NET 10 SDK in a podman container against this repo (no local SDK needed).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
podman volume exists jellyshare-nuget || podman volume create jellyshare-nuget >/dev/null
exec podman run --rm -v "$ROOT:/repo:Z" -v jellyshare-nuget:/root/.nuget -w /repo \
  -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 mcr.microsoft.com/dotnet/sdk:10.0 dotnet "$@"
