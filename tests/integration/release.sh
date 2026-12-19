#!/usr/bin/env bash
# Integration test for the release: builds versions 0.1.0.0 and 0.2.0.0 into a test repository, serves it on the
# test network, installs 0.1.0.0 on B through Jellyfin's catalog, then lets Jellyfin update it to 0.2.0.0.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
bash "$ROOT/tests/integration/env.sh" up
REPO_HOST=jshare-repo
URL="http://$REPO_HOST:8000"
export RELEASE_DIR="$ROOT/build/release-test" # never the real build/release, whose manifest keeps past releases
rm -rf "$RELEASE_DIR"
VERSION=0.1.0.0 "$ROOT/scripts/release.sh" "$URL" "Integration test build."
VERSION=0.2.0.0 "$ROOT/scripts/release.sh" "$URL" "Integration test upgrade."

podman rm -f "$REPO_HOST" >/dev/null 2>&1 || true
trap 'podman rm -f "$REPO_HOST" >/dev/null 2>&1 || true' EXIT
podman run -d --name "$REPO_HOST" --network jshare-spike -v "$RELEASE_DIR:/srv:ro,Z" -w /srv \
  mcr.microsoft.com/playwright/python:v1.49.0-noble python3 -m http.server 8000 >/dev/null

python3 -I "$ROOT/tests/integration/release_check.py" "$ROOT/spikes/01-forced-relay" "$URL/manifest.json"
