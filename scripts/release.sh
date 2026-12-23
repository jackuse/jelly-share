#!/usr/bin/env bash
# Build a release of the plugin and the Jellyfin plugin repository manifest that lists it.
#
#   ./scripts/release.sh BASE_URL [CHANGELOG]
#
# BASE_URL is where build/release/ will be served from, e.g. https://example.org/jellyshare.
# Writes build/release/jellyshare_<version>.zip and build/release/manifest.json. An existing
# manifest.json keeps its other versions, so successive releases accumulate in one manifest.
# Upload both files to BASE_URL; in Jellyfin, add BASE_URL/manifest.json under
# Dashboard -> Plugins -> Repositories.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
BASE_URL="${1:?usage: release.sh BASE_URL [CHANGELOG]}"
CHANGELOG="${2:-}"
OUT="${RELEASE_DIR:-$ROOT/build/release}" # RELEASE_DIR: the integration test writes elsewhere
CSPROJ="$ROOT/src/Jellyfin.Plugin.JellyShare/Jellyfin.Plugin.JellyShare.csproj"
# VERSION=x.y.z.w in the environment overrides <AssemblyVersion> (the upgrade test builds two versions).
VERSION="${VERSION:-$(sed -n 's:.*<AssemblyVersion>\(.*\)</AssemblyVersion>.*:\1:p' "$CSPROJ")}"
TARGET_ABI="$("$ROOT/scripts/jellyfin-version.sh" --abi)" # the Jellyfin version the plugin is built against

rm -rf "$ROOT/build/release-bin" && mkdir -p "$OUT"
"$ROOT/scripts/dotnet.sh" build src/Jellyfin.Plugin.JellyShare -c Release -o /repo/build/release-bin \
  -p:AssemblyVersion="$VERSION" -p:FileVersion="$VERSION" 2>&1 \
  | grep -E "error|Build succeeded" | sort -u
[ -f "$ROOT/build/release-bin/Jellyfin.Plugin.JellyShare.dll" ] || { echo "build failed" >&2; exit 1; }

python3 -I - "$ROOT/build/release-bin" "$OUT" "$VERSION" "$TARGET_ABI" "${BASE_URL%/}" "$CHANGELOG" <<'PY'
import datetime, hashlib, json, os, sys, zipfile

bin_dir, out, version, abi, base, changelog = sys.argv[1:]
name = "jellyshare_%s.zip" % version
path = os.path.join(out, name)
with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
    for dll in ("Jellyfin.Plugin.JellyShare.dll", "JellyShare.Core.dll"):
        # A fixed date keeps the zip, and so its checksum, stable across rebuilds of the same dlls.
        info = zipfile.ZipInfo(dll, date_time=(2026, 1, 1, 0, 0, 0))
        info.compress_type = zipfile.ZIP_DEFLATED
        with open(os.path.join(bin_dir, dll), "rb") as f:
            z.writestr(info, f.read())
with open(path, "rb") as f:
    checksum = hashlib.md5(f.read()).hexdigest()  # Jellyfin checks the package with MD5

manifest_path = os.path.join(out, "manifest.json")
plugin = {
    "guid": "6b7f4a52-6d2c-4a8e-9d51-3c1f0e7b2a90",
    "name": "Jelly Share",
    "description": "Share Jellyfin catalogs inside a small Circle of friends, without copying files.",
    "overview": "See and play your friends' titles from your own Jellyfin, over Tailscale.",
    "owner": "jelly-share",
    "category": "General",
    "imageUrl": "https://raw.githubusercontent.com/jackuse/jelly-share/main/docs/images/logo-banner.png",
    "versions": [],
}
if os.path.exists(manifest_path):
    with open(manifest_path) as f:
        old = [p for p in json.load(f) if p.get("guid") == plugin["guid"]]
    if old:
        plugin["versions"] = [v for v in old[0]["versions"] if v["version"] != version]
plugin["versions"].insert(0, {
    "version": version,
    "changelog": changelog,
    "targetAbi": abi,
    "sourceUrl": "%s/%s" % (base, name),
    "checksum": checksum,
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
})
plugin["versions"].sort(key=lambda v: tuple(int(x) for x in v["version"].split(".")), reverse=True)
with open(manifest_path, "w") as f:
    json.dump([plugin], f, indent=2)
print("%s  md5 %s" % (path, checksum))
print(manifest_path)
PY
rm -rf "$ROOT/build/release-bin"
