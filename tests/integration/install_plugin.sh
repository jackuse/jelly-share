#!/usr/bin/env bash
# Builds the plugin and installs it on the given test servers (default: A, the viewer), then restarts them.
#   install_plugin.sh [a] [b] [c]
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SPIKE="$ROOT/spikes/01-forced-relay"
"$ROOT/scripts/dotnet.sh" build src/Jellyfin.Plugin.JellyShare -c Release -o /repo/build/plugin 2>&1 | grep -E "error|Build succeeded" | sort -u
for server in "${@:-a}"; do
  DEST="$SPIKE/data/$server/config/plugins/JellyShare_0.1.0.0"
  rm -rf "$DEST" && mkdir -p "$DEST"
  cp "$ROOT/build/plugin/Jellyfin.Plugin.JellyShare.dll" "$ROOT/build/plugin/JellyShare.Core.dll" "$DEST/"
  podman restart "jelly-$server" >/dev/null
done
