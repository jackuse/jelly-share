"""Prepares owner C of the test environment for recording the HTTP contract (ContractRecorder.cs, run by tests/matrix.sh).
C must be as tests/integration/playback.sh leaves it (run that first): Tears of Steel, four Severance episodes, and the
Jelly Share plugin, which serves the intro marker written here.

It adds what the Playback suite does not need, so that suite's titles and counts are untouched:
- a "Contract movies" library with one title in two files (two versions), each with an external French subtitle;
- circle-contract (no cap) and circle-contract-capped (a cap every title is over), who see the Playback libraries
  and Contract movies;
- the intro marker of episode 3, which C drops whenever it refreshes the episode.

argv: spike folder. Idempotent.
"""
import os, shutil, sys, time, urllib.parse

SPIKE = sys.argv[1]
sys.path.insert(0, SPIKE)
from setup import C, PW, call, library, login, user, wait  # spike helpers
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "../integration"))
from markers import seed_intro

CAP = 100_000
PLAYBACK = os.path.join(SPIKE, "media/c/playback")
VERSIONS = os.path.join(SPIKE, "media/c/contract/movies/Versions Test (2020) [tmdbid-424242]")

# Two files of one title: Jellyfin groups "Name - label.ext" files of one folder as versions of it.
os.makedirs(VERSIONS, exist_ok=True)
for label, source in (("1080p", "movies/Tears of Steel (2012) [tmdbid-133701]/Tears of Steel (2012) [tmdbid-133701].mkv"),
                      ("360p", "shows/Severance (2022) [tvdbid-371980]/Season 01/Severance S01E03.mkv")):
    stem = os.path.join(VERSIONS, f"Versions Test (2020) [tmdbid-424242] - {label}")
    if not os.path.exists(stem + ".mkv"):
        shutil.copyfile(os.path.join(PLAYBACK, source), stem + ".mkv")
    with open(stem + ".fr.srt", "w") as f:
        f.write("1\n00:00:01,000 --> 00:00:03,000\nVersion " + label + "\n")

wait(C)
tc, _ = login(C, "admin")
folders = [library(C, tc, "Playback movies", "movies", "/media/playback/movies"),
           library(C, tc, "Playback shows", "tvshows", "/media/playback/shows"),
           library(C, tc, "Contract movies", "movies", "/media/contract/movies")]
for name, cap in (("circle-contract", 0), ("circle-contract-capped", CAP)):
    uid = user(C, tc, name, folders)
    policy = call(C, "GET", f"/Users/{uid}", token=tc)["Policy"]
    policy["RemoteClientBitrateLimit"] = cap
    call(C, "POST", f"/Users/{uid}/Policy", policy, token=tc)

# Wait for the scan: the title in two files with their subtitles, and episode 3.
tok, uid = login(C, "circle-contract")
for _ in range(90):
    q = urllib.parse.urlencode({"userId": uid, "recursive": "true", "includeItemTypes": "Movie,Episode", "fields": "MediaSourceCount,MediaStreams,ProviderIds"})
    items = call(C, "GET", f"/Items?{q}", token=tok)["Items"]
    # By its id: C has Internet access, so the title gets the name TMDB gives 424242.
    versions = next((i for i in items if (i.get("ProviderIds") or {}).get("Tmdb") == "424242"), None)
    e3 = next((i for i in items if i.get("ParentIndexNumber") == 1 and i.get("IndexNumber") == 3), None)
    if versions and e3 and versions.get("MediaSourceCount") == 2 and any(s.get("IsExternal") for s in versions.get("MediaStreams") or []):
        break
    time.sleep(2)
else:
    sys.exit("C did not list Versions Test in two files with its subtitle")

seed_intro(SPIKE, "c", e3["Id"])
print(f"C ready for the contract recording: the title in two files {versions['Id']}, episode 3 {e3['Id']}")
