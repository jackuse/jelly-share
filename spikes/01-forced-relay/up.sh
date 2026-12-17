#!/usr/bin/env bash
# Throwaway spike: two Jellyfin 12 servers (A = viewer, B = owner) on one podman network.
set -euo pipefail
cd "$(dirname "$0")"
IMG=docker.io/jellyfin/jellyfin:latest
NET=jshare-spike

podman network exists "$NET" || podman network create "$NET"
mkdir -p data/{a,b}/{config,cache} media/b/movies media/a/circle

# A 20-second H.264/AAC test movie on B.
MOVIE_DIR="media/b/movies/Big Test Movie (2024)"
if [ ! -f "$MOVIE_DIR/Big Test Movie (2024).mkv" ]; then
  mkdir -p "$MOVIE_DIR"
  podman run --rm -v "$PWD/media/b/movies:/out:Z" --entrypoint /usr/lib/jellyfin-ffmpeg/ffmpeg "$IMG" \
    -hide_banner -loglevel error \
    -f lavfi -i testsrc2=size=1280x720:rate=24 -f lavfi -i sine=frequency=440 -t 20 \
    -c:v libx264 -pix_fmt yuv420p -c:a aac "/out/Big Test Movie (2024)/Big Test Movie (2024).mkv"
fi

run() { # name hostport mediadir
  podman rm -f "$1" >/dev/null 2>&1 || true
  podman run -d --name "$1" --network "$NET" -p "$2:8096" \
    -v "$PWD/data/${1#jelly-}/config:/config:Z" -v "$PWD/data/${1#jelly-}/cache:/cache:Z" \
    -v "$PWD/$3:/media:Z" "$IMG" >/dev/null
}
run jelly-a 18096 media/a
run jelly-b 18097 media/b
echo "A: http://localhost:18096  B: http://localhost:18097"
