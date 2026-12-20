"""Spike 04: versions of an episode as several .strm files; which label keeps the main item. Run on the test servers:
    python3 -I spikes/04-strm-versions/episode_labels.py spikes/01-forced-relay
It writes into A's Circle shows folder, so do not run a Sync meanwhile."""
import sys, time, os, shutil
sys.path.insert(0, sys.argv[1])
from setup import A, call, login
ta, _ = login(A, "admin")
vid = next(u for u in call(A, "GET", "/Users", token=ta) if u["Name"] == "admin")["Id"]
ROOT = os.path.join(sys.argv[1], "data/a/config/plugins/Jellyfin.Plugin.JellyShare/circle")
url = open(os.path.join(ROOT, "movies/Big Buck Bunny (2008) [tmdbid-10378]/Big Buck Bunny (2008) [tmdbid-10378].strm")).read()
def scan():
    call(A, "POST", "/Library/Refresh", token=ta, raw=True)
    task = next(t for t in call(A, "GET", "/ScheduledTasks", token=ta) if t["Key"] == "RefreshLibrary")
    time.sleep(5)
    for _ in range(120):
        if call(A, "GET", f"/ScheduledTasks/{task['Id']}", token=ta)["State"] == "Idle": break
        time.sleep(1)
    time.sleep(3)
def eps():
    return call(A, "GET", f"/Items?userId={vid}&recursive=true&includeItemTypes=Episode&fields=MediaSources,Path", token=ta)["Items"]
for labels in (["bob", "carol"], ["bob 1080p", "carol 720p"], ["bob 4K", "carol HD"]):
    sdir = os.path.join(ROOT, "shows/Spike Show (2020) [tvdbid-371980]/Season 01")
    os.makedirs(sdir, exist_ok=True)
    open(os.path.join(sdir, "Spike Show S01E01.strm"), "w").write(url)
    scan()
    e = eps()[0]; first = e["Id"]
    call(A, "POST", f"/UserFavoriteItems/{first}?userId={vid}", token=ta)
    call(A, "POST", f"/UserItems/{first}/UserData?userId={vid}", {"PlaybackPositionTicks": 300000000}, token=ta)
    for l in labels: open(os.path.join(sdir, f"Spike Show S01E01 - {l}.strm"), "w").write(url)
    scan()
    e = eps()[0]; ud = e.get("UserData", {})
    print(labels, "same id" if e["Id"] == first else "NEW id", "primary=", os.path.basename(e["Path"]), "fav=", ud.get("IsFavorite"), "pos=", ud.get("PlaybackPositionTicks"),
          "sources=", [s.get("Name") for s in e["MediaSources"]])
    shutil.rmtree(os.path.dirname(sdir)); scan()
