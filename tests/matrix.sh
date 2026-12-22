#!/usr/bin/env bash
# Runs every integration suite on one Jellyfin version, from fresh servers, then records that version's answers for
# the HTTP contract tests and runs them. Run it on the targeted version and on the next one before each release.
#   tests/matrix.sh [TAG]   a tag of docker.io/jellyfin/jellyfin: the targeted version (default, from
#                           Directory.Build.props), unstable, 12.5, ...
# The recorded answers land in tests/JellyShare.Core.Tests/Contract/TAG: for the targeted version, git diff shows what changed in
# Jellyfin's answers; for a new version, commit the folder once the plugin supports it.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TAG="${1:-$("$ROOT/scripts/jellyfin-version.sh" --tag)}"
export JELLYFIN_IMAGE="docker.io/jellyfin/jellyfin:$TAG"
podman pull -q "$JELLYFIN_IMAGE" >/dev/null # a moving tag (unstable) is tested at its latest build
echo "== Jellyfin $TAG: $(podman image inspect -f '{{index .Config.Labels "org.opencontainers.image.version"}} ({{.Created}})' "$JELLYFIN_IMAGE")"

bash "$ROOT/tests/integration/env.sh" reset
status=0
for suite in sync playback release; do
  echo "== $suite"
  bash "$ROOT/tests/integration/$suite.sh" || { echo "== $suite FAILED on Jellyfin $TAG"; status=1; }
done

echo "== HTTP contract"
# Needs C as playback.sh left it: its Playback libraries, and the plugin (to serve the intro marker). prepare.py adds
# the contract's own accounts and titles; ContractRecorder then runs MemberClient against C and saves every answer.
python3 -I "$ROOT/tests/contract/prepare.py" "$ROOT/spikes/01-forced-relay" \
  && JELLYSHARE_RECORD_VERSION="$TAG" JELLYSHARE_RECORD_OWNER=http://localhost:18098 JELLYSHARE_RECORD_PASSWORD=spike-pass \
     "$ROOT/scripts/dotnet.sh" test tests/JellyShare.Core.Tests --filter "FullyQualifiedName~ContractRecorder" \
  && "$ROOT/scripts/dotnet.sh" test tests/JellyShare.Core.Tests --filter "FullyQualifiedName~ContractTests" \
  || { echo "== HTTP contract FAILED on Jellyfin $TAG"; status=1; }

[ "$status" = 0 ] && echo "== Jellyfin $TAG: ALL PASSED" \
  || echo "== Jellyfin $TAG: FAILED. docs/jellyfin-behaviours.md says which Jellyfin behaviour each failed check guards."
exit "$status"
