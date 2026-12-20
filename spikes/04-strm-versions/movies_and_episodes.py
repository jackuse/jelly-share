"""Spike 04: does Jellyfin group "Name - label.strm" files as versions of a movie and an episode? Run on the test servers:
    python3 -I spikes/04-strm-versions/movies_and_episodes.py spikes/01-forced-relay
It writes into A's Circle folders, so do not run a Sync meanwhile."""
import sys, time, os, shutil
sys.path.insert(0, sys.argv[1])
from setup import A, call, login
ta, _ = login(A, "admin")
vid = next(u for u in call(A, "GET", "/Users", token=ta) if u["Name"] == "viewer")["Id"]
ROOT = os.path.join(sys.argv[1], "data/a/config/plugins/Jellyfin.Plugin.JellyShare/circle")
def scan():
    call(A, "POST", "/Library/Refresh", token=ta, raw=True)
    time.sleep(3)
    task = next(t for t in call(A, "GET", "/ScheduledTasks", token=ta) if t["Key"] == "RefreshLibrary")
    for _ in range(90):
        if call(A, "GET", f"/ScheduledTasks/{task['Id']}", token=ta)["State"] == "Idle": break
        time.sleep(1)
def items(kind):
    return call(A, "GET", f"/Items?userId={vid}&recursive=true&includeItemTypes={kind}&fields=MediaSources,Path", token=ta)["Items"]
def show(kind):
    for i in items(kind):
        ud = i.get("UserData", {})
        print(f"  {i['Id']} {i['Name']!r} {os.path.basename(i.get('Path',''))!r} fav={ud.get('IsFavorite')} pos={ud.get('PlaybackPositionTicks')}")
        for s in i.get("MediaSources", []): print(f"     source {s['Id']} name={s.get('Name')!r} path={os.path.basename(s.get('Path',''))!r}")

mdir = os.path.join(ROOT, "movies/Big Buck Bunny (2008) [tmdbid-10378]")
base = os.path.join(mdir, "Big Buck Bunny (2008) [tmdbid-10378].strm")
url = open(base).read()
bbb = next(i for i in items("Movie") if i["Name"].startswith("Big Buck"))
call(A, "POST", f"/UserFavoriteItems/{bbb['Id']}?userId={vid}", token=ta)
call(A, "POST", f"/UserItems/{bbb['Id']}/UserData?userId={vid}", {"PlaybackPositionTicks": 300000000}, token=ta)
print("== movie before"); show("Movie")
for label in ["bob 1080p", "carol 2160p"]:
    open(os.path.join(mdir, f"Big Buck Bunny (2008) [tmdbid-10378] - {label}.strm"), "w").write(url)
scan(); print("== movie with 2 versions added"); show("Movie")

sdir = os.path.join(ROOT, "shows/Spike Show (2020) [tvdbid-371980]/Season 01")
os.makedirs(sdir, exist_ok=True)
open(os.path.join(sdir, "Spike Show S01E01.strm"), "w").write(url)
scan(); print("== episode alone"); show("Episode")
for label in ["bob 1080p", "carol 2160p"]:
    open(os.path.join(sdir, f"Spike Show S01E01 - {label}.strm"), "w").write(url)
scan(); print("== episode with 2 versions"); show("Episode")

# clean up
for f in os.listdir(mdir):
    if " - " in f: os.remove(os.path.join(mdir, f))
shutil.rmtree(os.path.join(ROOT, "shows/Spike Show (2020) [tvdbid-371980]"))
scan(); print("== after cleanup"); show("Movie")
