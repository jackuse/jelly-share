"""Drives A and B through the REST API and checks what the Sync produced. Exits 1 on any failed check."""
import json, os, sys, time, urllib.parse, urllib.request, urllib.error

sys.path.insert(0, sys.argv[1])
from setup import A, B, call, login, wait, library, user, PW  # spike helpers

failures = []
def check(cond, msg):
    print(("PASS " if cond else "FAIL ") + msg)
    if not cond:
        failures.append(msg)

wait(A); wait(B)
ta, _ = login(A, "admin"); tb, _ = login(B, "admin")

# Owner side: Circle account sees Movies and Shows on B.
movies_b = library(B, tb, "Movies", "movies", "/media/movies")
shows_b = library(B, tb, "Shows", "tvshows", "/media/shows")
call(B, "POST", "/Library/Refresh", token=tb)
user(B, tb, "circle-a", [movies_b, shows_b])

# Viewer side: drop the spike's hand-made library, add A's own movies.
for f in call(A, "GET", "/Library/VirtualFolders", token=ta):
    if f["Name"] == "Circle movies" and any("/media/circle" in l for l in f["Locations"]):
        call(A, "DELETE", "/Library/VirtualFolders?" + urllib.parse.urlencode({"name": f["Name"]}), token=ta)
library(A, ta, "My movies", "movies", "/media/movies")
call(A, "POST", "/Library/Refresh", token=ta)

plugins = call(A, "GET", "/Plugins", token=ta)
check(any(p["Name"] == "Jelly Share" and p["Status"] == "Active" for p in plugins), "plugin is loaded and active on A")

# Wait until B has fully identified the episodes (index numbers + series TVDB id), or the Sync races B's own scan.
for _ in range(150):  # a fresh server needs a few minutes for its first scan
    eps = call(B, "GET", "/Items?recursive=true&includeItemTypes=Episode", token=tb)["Items"]
    series = call(B, "GET", "/Items?recursive=true&includeItemTypes=Series&fields=ProviderIds", token=tb)["Items"]
    if len(eps) >= 2 and all(e.get("IndexNumber") for e in eps) and series and all("Tvdb" in s.get("ProviderIds", {}) for s in series):
        break
    time.sleep(2)

added = call(A, "POST", "/JellyShare/Members", {"Name": "bob", "BaseUrl": "http://jelly-b:8096", "UserName": "circle-a", "Password": PW}, token=ta)
check(added["Name"] == "bob", "Member added through the plugin API")
cfg = call(A, "GET", "/JellyShare/Members", token=ta)
check("Token" not in json.dumps(cfg) and "Password" not in json.dumps(cfg), "member list exposes neither token nor password")

task = [t for t in call(A, "GET", "/ScheduledTasks", token=ta) if t["Key"] == "JellyShareSync"][0]
call(A, "POST", f"/ScheduledTasks/Running/{task['Id']}", token=ta)
for _ in range(60):
    t = call(A, "GET", f"/ScheduledTasks/{task['Id']}", token=ta)
    if t["State"] == "Idle" and t.get("LastExecutionResult"):
        break
    time.sleep(2)
check(t["LastExecutionResult"]["Status"] == "Completed", f"Sync task completed ({t['LastExecutionResult'].get('ErrorMessage')})")

data = os.path.join(sys.argv[1], "data/a/config")
strms = sorted(os.path.relpath(os.path.join(d, f), data) for d, _, fs in os.walk(data) for f in fs if f.endswith(".strm"))
print("  .strm files:", *strms, sep="\n    ")
names = [os.path.basename(s) for s in strms]
check("Big Buck Bunny (2008) [tmdbid-10378].strm" in names, "remote movie written as .strm")
check(not any("Sintel" in n for n in names), "own copy (Sintel) hides the Remote title")
check(sum(n.endswith(("S01E01.strm", "S01E02.strm")) for n in names) == 2, "both remote episodes written as .strm")
bbb = [s for s in strms if "Big Buck Bunny" in s][0]
content = open(os.path.join(data, bbb)).read().strip()
check(content == "http://localhost:8096/JellyShare/Play/movie-tmdb-10378", f".strm holds a token-free local URL ({content})")
subs = sorted(f for f in os.listdir(os.path.dirname(os.path.join(data, bbb))) if f.endswith(".srt"))
check(subs == ["Big Buck Bunny (2008) [tmdbid-10378].eng.srt", "Big Buck Bunny (2008) [tmdbid-10378].fra.forced.srt"],
      f"external subtitles copied next to the .strm ({subs})")

libs = {f["Name"] for f in call(A, "GET", "/Library/VirtualFolders", token=ta)}
check({"Circle movies", "Circle shows"} <= libs, "Circle libraries created")

for _ in range(150):  # a fresh server needs a few minutes for its first scan
    items = call(A, "GET", "/Items?recursive=true&includeItemTypes=Movie,Episode&fields=Path", token=ta)["Items"]
    circle = [i for i in items if "/circle/" in (i.get("Path") or "")]
    if len(circle) >= 4:
        break
    time.sleep(2)
check(len(circle) == 4, f"A indexed 4 Remote titles ({[i['Name'] for i in circle]})")

bbb_id = [i for i in circle if "Big Buck" in i["Name"]][0]["Id"]
for _ in range(30):
    streams = call(A, "GET", f"/Items?ids={bbb_id}&fields=MediaStreams", token=ta)["Items"][0].get("MediaStreams") or []
    st = sorted((x.get("Language"), x.get("IsForced"), x.get("IsExternal")) for x in streams if x["Type"] == "Subtitle")
    if len(st) == 2:
        break
    time.sleep(2)
check(st == [("eng", False, True), ("fra", True, True)], f"A lists the copied subtitles as external tracks, French forced ({st})")

# Second Sync must change nothing.
call(A, "POST", f"/ScheduledTasks/Running/{task['Id']}", token=ta)
time.sleep(5)
strms2 = sorted(os.path.relpath(os.path.join(d, f), data) for d, _, fs in os.walk(data) for f in fs if f.endswith(".strm"))
subs2 = sorted(f for f in os.listdir(os.path.dirname(os.path.join(data, bbb))) if f.endswith(".srt"))
check(strms2 == strms and subs2 == subs, "second Sync is a no-op (subtitles kept)")

# Revoked: B disables the Circle account; A must drop B's titles at the next Sync, then get them back once re-enabled.
def set_disabled(flag):
    uid = [u for u in call(B, "GET", "/Users", token=tb) if u["Name"] == "circle-a"][0]["Id"]
    pol = call(B, "GET", f"/Users/{uid}", token=tb)["Policy"]
    pol["IsDisabled"] = flag
    call(B, "POST", f"/Users/{uid}/Policy", pol, token=tb)

def run_sync():
    call(A, "POST", f"/ScheduledTasks/Running/{task['Id']}", token=ta)
    time.sleep(1)
    for _ in range(60):
        t = call(A, "GET", f"/ScheduledTasks/{task['Id']}", token=ta)
        if t["State"] == "Idle":
            return t
        time.sleep(1)

def strm_list():
    return sorted(os.path.relpath(os.path.join(d, f), data) for d, _, fs in os.walk(data) for f in fs if f.endswith(".strm"))

set_disabled(True)
try:
    run_sync()
    check(strm_list() == [], f"disabled Circle account => Member Revoked, titles dropped ({len(strm_list())} left)")
finally:
    set_disabled(False)
# Jellyfin revokes a user's tokens when it is disabled: the old token stays dead after re-enabling.
run_sync()
check(strm_list() == [], "re-enabled account alone is not enough: the old token stays revoked")
call(A, "POST", "/JellyShare/Members", {"Name": "bob", "BaseUrl": "http://jelly-b:8096", "UserName": "circle-a", "Password": PW}, token=ta)
run_sync()
check(strm_list() == strms, "re-adding the Member with the password brings the titles back")

# ---- Step 3: relayed playback -------------------------------------------------------------
from setup import PROFILE
import subprocess

circle_ids = [f["ItemId"] for f in call(A, "GET", "/Library/VirtualFolders", token=ta) if f["Name"].startswith("Circle ")]
vid = [u for u in call(A, "GET", "/Users", token=ta) if u["Name"] == "viewer"][0]["Id"]
pol = call(A, "GET", f"/Users/{vid}", token=ta)["Policy"]
pol.update({"EnableAllFolders": False, "EnabledFolders": circle_ids, "ForceRemoteSourceTranscoding": False})
call(A, "POST", f"/Users/{vid}/Policy", pol, token=ta)
run_sync()
check(call(A, "GET", f"/Users/{vid}", token=ta)["Policy"]["ForceRemoteSourceTranscoding"], "Sync forces the relay for users who see a Circle library")

vtok, _ = login(A, "viewer")
bbb_a = [i for i in call(A, "GET", f"/Items?userId={vid}&recursive=true&includeItemTypes=Movie", token=vtok)["Items"] if "Big Buck" in i["Name"]][0]

# Like jellyfin-web, the client renders text subtitles itself (as WebVTT); without this A burns them in.
WEB_PROFILE = dict(PROFILE, SubtitleProfiles=[{"Format": "vtt", "Method": "External"}])

def play_first_bytes():
    pi = call(A, "POST", f"/Items/{bbb_a['Id']}/PlaybackInfo?userId={vid}",
              {"DeviceProfile": WEB_PROFILE, "MaxStreamingBitrate": 120_000_000, "AutoOpenLiveStream": True}, token=vtok)
    ms = pi["MediaSources"][0]
    url = A + ms["TranscodingUrl"] + ("" if "ApiKey=" in ms["TranscodingUrl"] else "&ApiKey=" + vtok)
    with urllib.request.urlopen(urllib.request.Request(url, headers={"Range": "bytes=0-3"}), timeout=120) as r:
        return ms, r.read(4)

ms, head = play_first_bytes()
check(not ms["SupportsDirectPlay"] and ms.get("TranscodingUrl"), "client is told to play through A, not the .strm URL")
check(head == bytes.fromhex("1a45dfa3"), f"client plays B's file through A, raw under the cap (first bytes {head.hex()}, expected Matroska)")

fr = [x for x in ms["MediaStreams"] if x["Type"] == "Subtitle" and x.get("Language") == "fra"][0]
with urllib.request.urlopen(f"{A}/Videos/{bbb_a['Id']}/{ms['Id']}/Subtitles/{fr['Index']}/Stream.vtt?ApiKey={vtok}", timeout=30) as r:
    vtt = r.read().decode()
check(vtt.startswith("WEBVTT") and "Bonjour le cercle" in vtt, "client gets the French subtitle from A, converted to WebVTT")

try:
    urllib.request.urlopen(A + "/JellyShare/Play/movie-tmdb-10378", timeout=30)
    check(False, "Play URL refuses non-loopback callers")
except urllib.error.HTTPError as e:
    check(e.code == 403, f"Play URL refuses non-loopback callers ({e.code})")

cuid = [u for u in call(B, "GET", "/Users", token=tb) if u["Name"] == "circle-a"][0]["Id"]
def set_cap(bps):
    p = call(B, "GET", f"/Users/{cuid}", token=tb)["Policy"]
    p["RemoteClientBitrateLimit"] = bps
    call(B, "POST", f"/Users/{cuid}/Policy", p, token=tb)
def follow_hls(base_url):
    """Fetch an HLS playlist chain down to its first segment, so the server really starts streaming."""
    url = base_url
    for _ in range(3):
        with urllib.request.urlopen(url, timeout=180) as r:
            body = r.read()
        if not body.startswith(b"#EXT"):
            return body
        nxt = [l for l in body.decode().splitlines() if l and not l.startswith("#")][0]
        url = urllib.parse.urljoin(url, nxt)
    return body

def wait_container(expected):
    """After a Sync saw the cap change, A re-probes in the background: wait until it reports the new format."""
    for _ in range(30):
        pi = call(A, "POST", f"/Items/{bbb_a['Id']}/PlaybackInfo?userId={vid}",
                  {"DeviceProfile": PROFILE, "MaxStreamingBitrate": 120_000_000, "AutoOpenLiveStream": False}, token=vtok)
        if pi["MediaSources"][0].get("Container") == expected:
            return
        time.sleep(2)

def client_plays_with_seek():
    pi = call(A, "POST", f"/Items/{bbb_a['Id']}/PlaybackInfo?userId={vid}",
              {"DeviceProfile": PROFILE, "MaxStreamingBitrate": 120_000_000, "AutoOpenLiveStream": True}, token=vtok)
    src = pi["MediaSources"][0]
    url = A + src["TranscodingUrl"]
    url += "" if "ApiKey=" in url else "&ApiKey=" + vtok
    return src, url

set_cap(200_000)
try:
    run_sync()
    wait_container("hls")
    src, url = client_plays_with_seek()
    check(src.get("Container") == "hls" and src.get("RunTimeTicks"),
          f"over the cap, A sees an HLS source with a runtime (container={src.get('Container')}, RunTimeTicks={src.get('RunTimeTicks')})")
    if src.get("Container") == "hls":
        body = urllib.request.urlopen(url, timeout=60).read().decode()
        variant = urllib.parse.urljoin(url, [l for l in body.splitlines() if l and not l.startswith("#")][0])
        check("live.m3u8" not in variant, f"over the cap, A serves a normal (non-live) playlist ({variant.split('?')[0].rsplit('/', 1)[-1]})")
        main = urllib.request.urlopen(variant, timeout=60).read().decode()
        segs = [l for l in main.splitlines() if l and not l.startswith("#")]
        seg = urllib.request.urlopen(urllib.parse.urljoin(variant, segs[-1]), timeout=120).read()
        check(len(seg) > 1000, f"over the cap, seeking to the last segment works ({len(seg)} bytes)")
    out = subprocess.run(["podman", "exec", "jelly-a", "sh", "-c",
                          "curl -s -m 60 http://localhost:8096/JellyShare/Play/movie-tmdb-10378 | head -c 200"], capture_output=True, text=True).stdout
    check(out.startswith("#EXTM3U") and "ApiKey" not in out and "/JellyShare/Play/movie-tmdb-10378/segment/" in out,
          "over the cap, the Play URL serves B's playlist rewritten to token-free local segment URLs")
finally:
    set_cap(0)

run_sync()
wait_container("mkv")
_, head = play_first_bytes()
check(head == bytes.fromhex("1a45dfa3"), f"back under the cap, the raw file plays again (first bytes {head.hex()})")

print(f"\n{'ALL PASSED' if not failures else str(len(failures)) + ' FAILED'}")
sys.exit(1 if failures else 0)
