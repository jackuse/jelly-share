#!/usr/bin/env bash
# Prints the Jellyfin version the plugin targets, read from Directory.Build.props, the only place it is written.
#   jellyfin-version.sh          12.4.0    (the Jellyfin.Controller package version)
#   jellyfin-version.sh --tag    12.4      (the docker.io/jellyfin/jellyfin image tag)
#   jellyfin-version.sh --abi    12.4.0.0  (the plugin manifest's targetAbi)
#   jellyfin-version.sh --image  docker.io/jellyfin/jellyfin:12.4
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
V="$(sed -n 's:.*<JellyfinVersion>\(.*\)</JellyfinVersion>.*:\1:p' "$ROOT/Directory.Build.props")"
[ -n "$V" ] || { echo "no <JellyfinVersion> in $ROOT/Directory.Build.props" >&2; exit 1; }
case "${1:-}" in
  "") echo "$V" ;;
  --tag) echo "${V%.*}" ;;
  --abi) echo "$V.0" ;;
  --image) echo "docker.io/jellyfin/jellyfin:${V%.*}" ;;
  *) echo "usage: jellyfin-version.sh [--tag|--abi|--image]" >&2; exit 2 ;;
esac
