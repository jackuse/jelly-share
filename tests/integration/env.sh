#!/usr/bin/env bash
# Test environment: two Jellyfin servers, A = viewer (http://localhost:18096) and B = owner (http://localhost:18097).
#   env.sh [up]   create the servers if they are not running, then initialise them (wizard, libraries, accounts).
#                 Safe to rerun: running servers are kept and the initialisation is idempotent.
#   env.sh reset  delete both servers and their data, then do `up` from scratch.
#   env.sh down   stop and remove both servers (data is kept).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SPIKE="$ROOT/spikes/01-forced-relay"
A=http://localhost:18096
B=http://localhost:18097

answers() { curl -sf -o /dev/null --max-time 3 "$1/System/Info/Public"; }
running() { [ "$(podman inspect -f '{{.State.Running}}' "$1" 2>/dev/null)" = true ]; }

down() { podman rm -f jelly-a jelly-b >/dev/null 2>&1 || true; }

up() {
  if running jelly-a && running jelly-b; then
    echo "Servers already running."
  else
    bash "$SPIKE/up.sh"
  fi
  echo -n "Waiting for A and B"
  for _ in $(seq 120); do
    answers "$A" && answers "$B" && { echo " ok"; break; }
    echo -n .; sleep 2
  done
  answers "$A" && answers "$B" || { echo; echo "Servers did not come up" >&2; exit 1; }
  # Wizard, libraries, admin/viewer on A, admin/circle-a on B. Idempotent.
  (cd "$SPIKE" && python3 -I setup.py >/dev/null)
  echo "Test environment ready: A=$A (viewer) B=$B (owner). Accounts and password: $SPIKE/setup.py"
}

case "${1:-up}" in
  up) up ;;
  down) down ;;
  reset)
    down
    podman unshare rm -rf "$SPIKE/data"
    up ;;
  *) echo "usage: $0 [up|reset|down]" >&2; exit 2 ;;
esac
