#!/usr/bin/env bash
# Integration test for the Sync, against the two spike servers (A = viewer, B = owner).
# Creates and initialises the servers if needed (tests/integration/env.sh).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
bash "$ROOT/tests/integration/env.sh" up
SPIKE="$ROOT/spikes/01-forced-relay"
IMG=docker.io/jellyfin/jellyfin:latest

clip() { # dir/file.mkv under a media root
  local root="$1" rel="$2"
  [ -f "$root/$rel" ] && return
  mkdir -p "$(dirname "$root/$rel")"
  podman run --rm -v "$root:/out:Z" --entrypoint /usr/lib/jellyfin-ffmpeg/ffmpeg "$IMG" -hide_banner -loglevel error \
    -f lavfi -i testsrc2=size=640x360:rate=24 -f lavfi -i sine=frequency=440 -t 5 \
    -c:v libx264 -pix_fmt yuv420p -c:a aac "/out/$rel"
}

# B (owner): two movies and two episodes, identified by the folder names.
clip "$SPIKE/media/b" "movies/Big Buck Bunny (2008) [tmdbid-10378]/Big Buck Bunny (2008) [tmdbid-10378].mkv"
clip "$SPIKE/media/b" "movies/Sintel (2010) [tmdbid-45745]/Sintel (2010) [tmdbid-45745].mkv"
clip "$SPIKE/media/b" "shows/Silo (2023) [tvdbid-403245]/Season 01/Silo S01E01.mkv"
clip "$SPIKE/media/b" "shows/Silo (2023) [tvdbid-403245]/Season 01/Silo S01E02.mkv"
# Elephants Dream is a 12 Mbit/s file (about 90 MB): above Jellyfin's 8 Mbit/s DeviceProfile default.
clip60() { local rel="$1" f="$SPIKE/media/b/$1"; [ -f "$f" ] && [ "$(stat -c %s "$f")" -gt 60000000 ] && return; mkdir -p "$(dirname "$f")"; podman run --rm -v "$SPIKE/media/b:/out:Z" --entrypoint /usr/lib/jellyfin-ffmpeg/ffmpeg "$IMG" -hide_banner -loglevel error -y -f lavfi -i testsrc2=size=1280x720:rate=24 -f lavfi -i sine=frequency=440 -t 60 -c:v libx264 -pix_fmt yuv420p -b:v 12M -minrate 12M -maxrate 12M -bufsize 6M -x264-params nal-hrd=cbr -c:a aac "/out/$rel"; }
clip60 "movies/Elephants Dream (2006) [tmdbid-9761]/Elephants Dream (2006) [tmdbid-9761].mkv"
# ... and a second, 360p version of it: Jellyfin groups both files as one title with two versions.
clip "$SPIKE/media/b" "movies/Elephants Dream (2006) [tmdbid-9761]/Elephants Dream (2006) [tmdbid-9761] - 360p.mkv"
# Big Buck Bunny has external French (forced) and English subtitles.
printf "1\n00:00:01,000 --> 00:00:03,000\nBonjour le cercle\n" > "$SPIKE/media/b/movies/Big Buck Bunny (2008) [tmdbid-10378]/Big Buck Bunny (2008) [tmdbid-10378].fr.forced.srt"
printf "1\n00:00:01,000 --> 00:00:03,000\nHello circle\n" > "$SPIKE/media/b/movies/Big Buck Bunny (2008) [tmdbid-10378]/Big Buck Bunny (2008) [tmdbid-10378].en.srt"
# C (second owner) has its own copy of Big Buck Bunny, and one title nobody else has.
clip "$SPIKE/media/c" "movies/Big Buck Bunny (2008) [tmdbid-10378]/Big Buck Bunny (2008) [tmdbid-10378].mkv"
clip "$SPIKE/media/c" "movies/Cosmos Laundromat (2015) [tmdbid-358332]/Cosmos Laundromat (2015) [tmdbid-358332].mkv"
# A (viewer) owns Sintel itself: it must NOT appear as a Remote title.
clip "$SPIKE/media/a" "movies/Sintel (2010) [tmdbid-45745]/Sintel (2010) [tmdbid-45745].mkv"

# Build and install the plugin on A.
"$ROOT/scripts/dotnet.sh" build src/Jellyfin.Plugin.JellyShare -c Release -o /repo/build/plugin 2>&1 | grep -E "error|Build succeeded" | sort -u
DEST="$SPIKE/data/a/config/plugins/JellyShare_0.1.0.0"
rm -rf "$DEST" && mkdir -p "$DEST"
cp "$ROOT/build/plugin/Jellyfin.Plugin.JellyShare.dll" "$ROOT/build/plugin/JellyShare.Core.dll" "$DEST/"
podman restart jelly-a >/dev/null

python3 -I "$ROOT/tests/integration/sync_check.py" "$SPIKE"
