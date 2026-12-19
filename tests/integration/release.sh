#!/usr/bin/env bash
# Integration test for the release: builds it, serves build/release/ on the test network,
# and installs the plugin on B from that repository through Jellyfin's catalog.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
bash "$ROOT/tests/integration/env.sh" up
REPO_HOST=jshare-repo
URL="http://$REPO_HOST:8000"
"$ROOT/scripts/release.sh" "$URL" "Integration test build."

podman rm -f "$REPO_HOST" >/dev/null 2>&1 || true
trap 'podman rm -f "$REPO_HOST" >/dev/null 2>&1 || true' EXIT
podman run -d --name "$REPO_HOST" --network jshare-spike -v "$ROOT/build/release:/srv:ro,Z" -w /srv \
  mcr.microsoft.com/playwright/python:v1.49.0-noble python3 -m http.server 8000 >/dev/null

python3 -I "$ROOT/tests/integration/release_check.py" "$ROOT/spikes/01-forced-relay" "$URL/manifest.json"
