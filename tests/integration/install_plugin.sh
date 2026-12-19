#!/usr/bin/env bash
# Builds the plugin and installs it on A (the viewer), then restarts A.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SPIKE="$ROOT/spikes/01-forced-relay"
"$ROOT/scripts/dotnet.sh" build src/Jellyfin.Plugin.JellyShare -c Release -o /repo/build/plugin 2>&1 | grep -E "error|Build succeeded" | sort -u
DEST="$SPIKE/data/a/config/plugins/JellyShare_0.1.0.0"
rm -rf "$DEST" && mkdir -p "$DEST"
cp "$ROOT/build/plugin/Jellyfin.Plugin.JellyShare.dll" "$ROOT/build/plugin/JellyShare.Core.dll" "$DEST/"
podman restart jelly-a >/dev/null
