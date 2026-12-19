"""Probe load: how long A takes to probe N new Remote titles, and how many bytes the owner (B) sends for it.

Run after tests/integration/sync.sh (A has the plugin and bob as a Member). Do not log in to A or B as admin
while it runs: the spike helpers share one DeviceId, so a second login revokes this script's token.
    python3 -I spikes/03-probe-load/run.py [N]

It creates N movies on B (hard links to one 10-minute 1080p clip, fake IMDb ids, metadata fetchers off on B) in
a "Load" library, Syncs A, then waits until every one of them has a runtime on A. Cleans up afterwards.
"""
import functools, os, subprocess, sys, time, urllib.parse

print = functools.partial(print, flush=True)

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SPIKE = os.path.join(ROOT, "spikes", "01-forced-relay")
sys.path.insert(0, SPIKE)
from setup import A, B, call, login, wait, user  # spike helpers

N = int(sys.argv[1]) if len(sys.argv) > 1 else 200
LOAD = os.path.join(SPIKE, "media", "b", "load")
CLIP = os.path.join(SPIKE, "media", "b", "load-source.mkv")
FIRST_ID = 99990000  # fake IMDb ids (tt9999xxxx): unique keys that match no real title


def sh(*args):
    return subprocess.run(args, check=True, capture_output=True, text=True).stdout


def b_tx_bytes():
    """Bytes B has sent on its network interface since it started."""
    for line in sh("podman", "exec", "jelly-b", "cat", "/proc/net/dev").splitlines():
        name, _, rest = line.partition(":")
        if name.strip() == "eth0":
            return int(rest.split()[8])
    raise SystemExit("no eth0 in jelly-b")


def make_clip():
    if os.path.exists(CLIP):
        return
    # Roughly 8 Mbit/s for 10 minutes, about 600 MB: the size class of a real 1080p movie file.
    sh("podman", "run", "--rm", "-v", os.path.dirname(CLIP) + ":/out:Z", "--entrypoint", "/usr/lib/jellyfin-ffmpeg/ffmpeg",
       "docker.io/jellyfin/jellyfin:latest", "-hide_banner", "-loglevel", "error",
       "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=24", "-f", "lavfi", "-i", "sine=frequency=440", "-t", "600",
       "-c:v", "libx264", "-preset", "ultrafast", "-b:v", "8M", "-c:a", "aac", "/out/" + os.path.basename(CLIP))


def sync_a(ta):
    task = [t for t in call(A, "GET", "/ScheduledTasks", token=ta) if t["Key"] == "JellyShareSync"][0]
    call(A, "POST", f"/ScheduledTasks/Running/{task['Id']}", token=ta)
    time.sleep(1)
    while call(A, "GET", f"/ScheduledTasks/{task['Id']}", token=ta)["State"] != "Idle":
        time.sleep(1)


def main():
    wait(A); wait(B)
    ta, _ = login(A, "admin"); tb, _ = login(B, "admin")
    if not any(m["Name"] == "bob" for m in call(A, "GET", "/JellyShare/Members", token=ta)):
        raise SystemExit("A has no Member bob: run tests/integration/sync.sh first")

    make_clip()
    os.makedirs(LOAD, exist_ok=True)
    for i in range(N):
        d = os.path.join(LOAD, f"Load Title {i:04d} (2001) [imdbid-tt{FIRST_ID + i}]")
        os.makedirs(d, exist_ok=True)
        f = os.path.join(d, os.path.basename(d) + ".mkv")
        if not os.path.exists(f):
            os.link(CLIP, f)

    folders = {f["Name"]: f for f in call(B, "GET", "/Library/VirtualFolders", token=tb)}
    no_fetch = {"TypeOptions": [{"Type": "Movie", "MetadataFetchers": [], "ImageFetchers": []}],
                "EnableEmbeddedTitles": False, "EnableChapterImageExtraction": False}
    b_users = {u["Name"]: u for u in call(B, "GET", "/Users", token=tb)}
    circle_folders = call(B, "GET", f"/Users/{b_users['circle-a']['Id']}", token=tb)["Policy"]["EnabledFolders"]
    try:
        if "Load" not in folders:
            q = urllib.parse.urlencode({"name": "Load", "collectionType": "movies", "paths": "/media/load", "refreshLibrary": "true"})
            call(B, "POST", f"/Library/VirtualFolders?{q}", {"LibraryOptions": no_fetch}, token=tb, raw=True)
            folders = {f["Name"]: f for f in call(B, "GET", "/Library/VirtualFolders", token=tb)}
        user(B, tb, "circle-a", circle_folders + [folders["Load"]["ItemId"]])
        print(f"waiting for B to index {N} titles...", flush=True)
        while True:
            n = call(B, "GET", f"/Items?recursive=true&includeItemTypes=Movie&parentId={folders['Load']['ItemId']}&limit=0", token=tb)["TotalRecordCount"]
            if n >= N:
                break
            time.sleep(3)

        tx0, t0 = b_tx_bytes(), time.time()
        sync_a(ta)
        t_sync = time.time()
        listed = probed = 0
        t_listed = None
        while time.time() - t0 < 3600:
            # By path: A fetches metadata for the fake ids too, and renames most titles after real TMDB entries.
            items = [i for i in call(A, "GET", "/Items?recursive=true&includeItemTypes=Movie&fields=Path", token=ta)["Items"]
                     if "Load Title" in (i.get("Path") or "")]
            listed = len(items)
            probed = sum(1 for i in items if i.get("RunTimeTicks"))
            if listed >= N and t_listed is None:
                t_listed = time.time()
            if probed >= N:
                break
            time.sleep(2)
        t1, tx1 = time.time(), b_tx_bytes()
        print(f"N={N}: Sync {t_sync - t0:.0f} s, listed after {(t_listed or t1) - t0:.0f} s, "
              f"all probed after {t1 - t0:.0f} s ({probed}/{N}); "
              f"probing alone {t1 - (t_listed or t1):.0f} s = {(t1 - (t_listed or t1)) / max(probed, 1):.2f} s/title; "
              f"B sent {(tx1 - tx0) / 1e6:.1f} MB = {(tx1 - tx0) / 1e6 / max(probed, 1):.2f} MB/title "
              f"(clip {os.path.getsize(CLIP) / 1e6:.0f} MB)")
    finally:
        user(B, tb, "circle-a", circle_folders)
        if "Load" in {f["Name"] for f in call(B, "GET", "/Library/VirtualFolders", token=tb)}:
            call(B, "DELETE", "/Library/VirtualFolders?" + urllib.parse.urlencode({"name": "Load"}), token=tb, raw=True)
        subprocess.run(["podman", "unshare", "rm", "-rf", LOAD], check=False)
        sync_a(ta)
        sync_a(ta)  # a Catalog that lost more than half its titles is only applied at the second Sync


if __name__ == "__main__":
    main()
