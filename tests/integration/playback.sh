#!/usr/bin/env bash
# Integration test for playback features (phase 2 of the test plan): audio tracks, PGS subtitles, episodes,
# specials, multi-episode files, next up, parental rating. C is the owner, with its own "Playback" libraries,
# so the Sync suite's titles and counts are untouched.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
bash "$ROOT/tests/integration/env.sh" up
SPIKE="$ROOT/spikes/01-forced-relay"
IMG="$("$ROOT/scripts/jellyfin-version.sh" --image)" # only makes the test media
export JELLYSHARE_MEDIA_IMAGE="$IMG"
MEDIA="$SPIKE/media/c/playback"
ff() { podman run --rm -v "$MEDIA:/out:Z" --entrypoint /usr/lib/jellyfin-ffmpeg/ffmpeg "$IMG" -hide_banner -loglevel error -y "$@"; }

# A movie with two audio tracks (English: a tone; French: silence, so a test can tell them apart), PGS subtitles
# (English) and embedded text subtitles (French).
MOVIE="movies/Tears of Steel (2012) [tmdbid-133701]/Tears of Steel (2012) [tmdbid-133701].mkv"
if [ ! -f "$MEDIA/$MOVIE" ]; then
  mkdir -p "$(dirname "$MEDIA/$MOVIE")"
  python3 -I "$ROOT/tests/integration/make_pgs.py" "$MEDIA/subs.sup" 640 360 1 4 6 9
  printf "1\n00:00:01,000 --> 00:00:09,000\nSous-titre incrust\xc3\xa9\n" > "$MEDIA/subs.srt"
  ff -f lavfi -i testsrc2=size=640x360:rate=24 -f lavfi -i sine=frequency=440 -f lavfi -i anullsrc=r=48000:cl=stereo -i /out/subs.sup -i /out/subs.srt \
    -t 12 -map 0:v -map 1:a -map 2:a -map 3:s -map 4:s -c:v libx264 -pix_fmt yuv420p -c:a aac -c:s:0 copy -c:s:1 srt \
    -metadata:s:a:0 language=eng -metadata:s:a:1 language=fra -metadata:s:s:0 language=eng -metadata:s:s:1 language=fra "/out/$MOVIE"
  rm -f "$MEDIA/subs.sup" "$MEDIA/subs.srt"
fi
# A series: one file holding two episodes, a third episode, and a special.
episode() {
  [ -f "$MEDIA/$1" ] && return
  mkdir -p "$(dirname "$MEDIA/$1")"
  ff -f lavfi -i testsrc2=size=640x360:rate=24 -f lavfi -i sine=frequency=440 -t 5 -c:v libx264 -pix_fmt yuv420p -c:a aac "/out/$1"
}
episode "shows/Severance (2022) [tvdbid-371980]/Season 01/Severance S01E01-E02.mkv"
episode "shows/Severance (2022) [tvdbid-371980]/Season 01/Severance S01E03.mkv"
episode "shows/Severance (2022) [tvdbid-371980]/Season 00/Severance S00E01.mkv"

# On C too: Jellyfin only serves an item's markers when the provider that made them is installed, and the test
# writes C's markers under Jelly Share's provider (a real owner would have Intro Skipper).
# A asks an owner about a title without markers again only a day later: start from a clean marker log.
rm -f "$SPIKE/data/a/config/plugins/Jellyfin.Plugin.JellyShare/markers.log"
bash "$ROOT/tests/integration/install_plugin.sh" a c
python3 -I "$ROOT/tests/integration/playback_check.py" "$SPIKE"
