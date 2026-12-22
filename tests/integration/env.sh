#!/usr/bin/env bash
# Test environment: three Jellyfin servers. A = viewer (http://localhost:18096), B and C = owners
# (http://localhost:18097, http://localhost:18098). A also publishes 8099, for the non-default port test.
#   env.sh [up]   create the servers if they are not running, then initialise them (wizard, libraries, accounts).
#                 Safe to rerun: running servers are kept and the initialisation is idempotent.
#   env.sh reset  delete all servers and their data, then do `up` from scratch.
#   env.sh down   stop and remove all servers (data is kept).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SPIKE="$ROOT/spikes/01-forced-relay"
A=http://localhost:18096
B=http://localhost:18097
C=http://localhost:18098

answers() { curl -sf -o /dev/null --max-time 3 "$1/System/Info/Public"; }
running() { [ "$(podman inspect -f '{{.State.Running}}' "$1" 2>/dev/null)" = true ]; }

down() { podman rm -f jelly-a jelly-b jelly-c >/dev/null 2>&1 || true; }
IMAGE="${JELLYFIN_IMAGE:-$("$ROOT/scripts/jellyfin-version.sh" --image)}"
export JELLYFIN_IMAGE="$IMAGE"
# A server created by an older up.sh lacks C or A's second port, or runs another Jellyfin: recreate them.
current() {
  running jelly-a && running jelly-b && running jelly-c && podman port jelly-a 8099 >/dev/null 2>&1 \
    && [ "$(podman inspect -f '{{.ImageName}}' jelly-a)" = "$IMAGE" ] && [ "$(podman inspect -f '{{.ImageName}}' jelly-c)" = "$IMAGE" ]
}

up() {
  if current; then
    echo "Servers already running."
  else
    bash "$SPIKE/up.sh"
  fi
  echo -n "Waiting for A, B and C"
  local ok=0
  for _ in $(seq 120); do
    if answers "$A" && answers "$B" && answers "$C"; then ok=1; echo " ok"; break; fi
    echo -n .; sleep 2
  done
  # A starting server can answer, then drop a request for a moment: setup.py retries those.
  [ "$ok" = 1 ] || { echo; echo "Servers did not come up" >&2; exit 1; }
  # Wizard on all three, libraries, admin/viewer on A, admin/circle-a on B. Idempotent.
  (cd "$SPIKE" && python3 -I setup.py >/dev/null)
  echo "Test environment ready: A=$A (viewer) B=$B C=$C (owners). Accounts and password: $SPIKE/setup.py"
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
