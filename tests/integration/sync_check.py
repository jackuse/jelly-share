"""Drives A and B through the REST API and checks what the Sync produced. Exits 1 on any failed check."""
import json, os, re, sys, time, urllib.parse, urllib.request, urllib.error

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

# ... and has read Big Buck Bunny's chapters: sync.sh may have just replaced that file.
for _ in range(60):
    if any(len(i.get("Chapters") or []) == 2 for i in call(B, "GET", "/Items?recursive=true&includeItemTypes=Movie&fields=Chapters&searchTerm=Big%20Buck", token=tb)["Items"]):
        break
    time.sleep(1)

# Start from no Member and the automatic playback address, whatever an interrupted run left behind.
for m in call(A, "GET", "/JellyShare/Members", token=ta):
    call(A, "DELETE", "/JellyShare/Members/" + urllib.parse.quote(m["Name"]), token=ta)
call(A, "POST", "/JellyShare/Settings", {"PlaybackBaseUrl": ""}, token=ta)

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
check(re.fullmatch(r"http://localhost:8096/JellyShare/Play/movie-tmdb-10378\?s=[0-9a-f]{64}", content) is not None,
      f".strm holds a local URL with this install's secret and no Circle account token ({content})")
SECRET = content.partition("?s=")[2]
subs = sorted(f for f in os.listdir(os.path.dirname(os.path.join(data, bbb))) if f.endswith(".srt"))
check(subs == ["Big Buck Bunny (2008) [tmdbid-10378].eng.srt", "Big Buck Bunny (2008) [tmdbid-10378].fra.forced.srt"],
      f"external subtitles copied next to the .strm ({subs})")

# jellyfin-web treats any ${...} in a plugin page as a translation key and strips it before the page script runs.
page = call(A, "GET", "/web/ConfigurationPage?name=Jelly%20Share", token=ta, raw=True)[2].decode()
check("Circle members" in page and "${" not in page, "config page holds no ${...} (jellyfin-web would rewrite it)")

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

# Before anyone plays them, and before any probe: CircleMediaProvider describes each title while it is indexed.
def described():
    ids = ",".join(i["Id"] for i in circle)
    got = call(A, "GET", f"/Items?ids={ids}&fields=MediaStreams,Chapters", token=ta)["Items"]
    return {i["Name"]: (bool(i.get("RunTimeTicks")), sorted({s["Type"] for s in i.get("MediaStreams") or []} & {"Audio", "Video"}), len(i.get("Chapters") or [])) for i in got}
for _ in range(15):
    seen = described()
    if all(v[:2] == (True, ["Audio", "Video"]) for v in seen.values()):
        break
    time.sleep(1)
check(all(v[:2] == (True, ["Audio", "Video"]) for v in seen.values()), f"Remote titles show their runtime and tracks before being played ({seen})")
bbb_chapters = lambda: [c.get("Name") for c in call(A, "GET", f"/Items?ids={bbb_id}&fields=Chapters", token=ta)["Items"][0].get("Chapters") or []]
check(bbb_chapters() == ["Opening", "Ending"], f"a Remote title has its owner's chapters ({bbb_chapters()})")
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

def listed_circle_items(types="Movie,Episode,Season,Series"):
    """What A's library shows from the Circle folder, once the scans the Sync asked for are done."""
    for _ in range(90):
        if all(t["State"] == "Idle" for t in call(A, "GET", "/ScheduledTasks", token=ta)):
            break
        time.sleep(1)
    items = call(A, "GET", f"/Items?recursive=true&includeItemTypes={types}&fields=Path", token=ta)["Items"]
    return sorted(i["Name"] for i in items if "/circle/" in (i.get("Path") or ""))

def strm_list():
    return sorted(os.path.relpath(os.path.join(d, f), data) for d, _, fs in os.walk(data) for f in fs if f.endswith(".strm"))

set_disabled(True)
try:
    run_sync()
    check(strm_list() == [], f"disabled Circle account => Member Revoked, titles dropped ({len(strm_list())} left)")
    left = listed_circle_items()
    check(left == [], f"... and A's library no longer lists them, series and seasons included ({left})")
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

def play_status(url):
    """HTTP status of a Play URL fetched from inside A (loopback)."""
    return subprocess.run(["podman", "exec", "jelly-a", "sh", "-c", f"curl -s -m 30 -r 0-3 -o /dev/null -w '%{{http_code}}' '{url}'"],
                          capture_output=True, text=True).stdout
check(play_status("http://localhost:8096/JellyShare/Play/movie-tmdb-10378") == "403", "Play URL refuses a loopback caller without the secret")

# A reverse proxy on the same host (nginx, Caddy, `tailscale serve`) makes outside clients arrive from loopback.
subprocess.run(["podman", "rm", "-f", "jshare-proxy"], capture_output=True)
subprocess.run(["podman", "run", "-d", "--name", "jshare-proxy", "--network", "container:jelly-a", "docker.io/library/caddy:2-alpine",
                "caddy", "reverse-proxy", "--from", ":8099", "--to", "localhost:8096"], check=True, capture_output=True)
try:
    def proxied(path):
        try:
            with urllib.request.urlopen(urllib.request.Request("http://localhost:18099" + path, headers={"Range": "bytes=0-3"}), timeout=30) as r:
                return r.status
        except urllib.error.HTTPError as e:
            return e.code
    for _ in range(20):  # wait for the proxy
        try:
            urllib.request.urlopen("http://localhost:18099/System/Info/Public", timeout=3)
            break
        except Exception:
            time.sleep(1)
    check(proxied("/JellyShare/Play/movie-tmdb-10378") == 403, "through a same-host reverse proxy, the Play URL without the secret is refused")
    check(proxied("/JellyShare/Play/movie-tmdb-10378?s=" + "0" * 64) == 403, "through a same-host reverse proxy, a wrong secret is refused")
finally:
    subprocess.run(["podman", "rm", "-f", "jshare-proxy"], capture_output=True)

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
    check(bbb_chapters() == ["Opening", "Ending"], f"over the cap, the chapters are still the file's ({bbb_chapters()})")
    if src.get("Container") == "hls":
        body = urllib.request.urlopen(url, timeout=60).read().decode()
        variant = urllib.parse.urljoin(url, [l for l in body.splitlines() if l and not l.startswith("#")][0])
        check("live.m3u8" not in variant, f"over the cap, A serves a normal (non-live) playlist ({variant.split('?')[0].rsplit('/', 1)[-1]})")
        main = urllib.request.urlopen(variant, timeout=60).read().decode()
        segs = [l for l in main.splitlines() if l and not l.startswith("#")]
        seg = urllib.request.urlopen(urllib.parse.urljoin(variant, segs[-1]), timeout=120).read()
        check(len(seg) > 1000, f"over the cap, seeking to the last segment works ({len(seg)} bytes)")
    out = subprocess.run(["podman", "exec", "jelly-a", "sh", "-c",
                          f"curl -s -m 60 'http://localhost:8096/JellyShare/Play/movie-tmdb-10378?s={SECRET}' | head -c 200"], capture_output=True, text=True).stdout
    check(out.startswith("#EXTM3U") and "ApiKey" not in out and "/JellyShare/Play/movie-tmdb-10378/segment/" in out,
          "over the cap, the Play URL serves B's playlist rewritten to token-free local segment URLs")
finally:
    set_cap(0)

run_sync()
wait_container("mkv")
_, head = play_first_bytes()
check(head == bytes.fromhex("1a45dfa3"), f"back under the cap, the raw file plays again (first bytes {head.hex()})")

# First Sync while a library scan is already running (what a fresh server does). Jellyfin queues the Sync's scan
# request, then drops it when the Sync task completes first; the Remote titles then wait for the next scheduled scan.
def circle_items():
    items = call(A, "GET", "/Items?recursive=true&includeItemTypes=Movie,Episode&fields=Path", token=ta)["Items"]
    return [i for i in items if "/circle/" in (i.get("Path") or "")]
def tasks_idle():
    for _ in range(60):
        if all(t["State"] == "Idle" for t in call(A, "GET", "/ScheduledTasks", token=ta)):
            return
        time.sleep(1)
for f in call(A, "GET", "/Library/VirtualFolders", token=ta):
    if f["Name"].startswith("Circle"):
        call(A, "DELETE", "/Library/VirtualFolders?" + urllib.parse.urlencode({"name": f["Name"], "refreshLibrary": "true"}), token=ta)
subprocess.run(["podman", "exec", "jelly-a", "rm", "-rf", "/config/plugins/Jellyfin.Plugin.JellyShare/circle"], check=True)
tasks_idle()
gone = len(circle_items())
call(A, "POST", "/Library/Refresh", token=ta)
time.sleep(0.5)
run_sync()
for _ in range(30):
    again = circle_items()
    if len(again) >= 4:
        break
    time.sleep(2)
check(gone == 0 and len(again) == 4, f"a first Sync during a library scan still gets its titles indexed ({gone} -> {len(again)})")


# ---- Config page API: status of each Member, settings, Sync now ----------------------------
settings = call(A, "GET", "/JellyShare/Settings", token=ta)
check(settings["EffectivePlaybackBaseUrl"] == "http://localhost:8096" and settings["PlaybackBaseUrl"] == "" and settings["LastSync"],
      f"settings: automatic playback address and last Sync ({settings['EffectivePlaybackBaseUrl']}, {settings['LastSync']})")
bob = [m for m in call(A, "GET", "/JellyShare/Members", token=ta) if m["Name"] == "bob"][0]
check(bob["Status"] == "Reachable" and bob["Titles"] >= 4 and bob["LastReachable"], f"member list shows bob online with his titles ({bob})")
live = call(A, "POST", "/JellyShare/Members/bob/Check", token=ta)
check(live["Status"] == "Reachable" and live["Titles"] == bob["Titles"], f"Check now reads bob's Catalog live ({live})")
status, _, body = call(A, "POST", "/JellyShare/Settings", {"PlaybackBaseUrl": "ftp://nope"}, token=ta, raw=True)
check(status == 400, f"settings refuse a non-http playback address ({status})")
# As through a reverse proxy: the call reaches A from its network address, not from loopback, so every play would be refused.
for bad, says in (("http://jelly-a:8096", "refused"), ("http://localhost:1", "cannot reach itself"), ("http://localhost:8096/elsewhere", "does not answer")):
    status, _, body = call(A, "POST", "/JellyShare/Settings", {"PlaybackBaseUrl": bad}, token=ta, raw=True)
    check(status == 400 and says in body.decode(), f"settings refuse a playback address that cannot play: {bad} ({status}, {body.decode()[:60]})")
check(call(A, "GET", "/JellyShare/Settings", token=ta)["PlaybackBaseUrl"] == "", "a refused playback address is not saved")

# ---- The Android phone app: its player only takes HLS from the server, and it closes on anything else -----------
tokens = {}
def playback_as(client, item):
    """What A offers a client that can play every file as is, under the name that client gives Jellyfin."""
    phone = {"MaxStreamingBitrate": 120_000_000, "DirectPlayProfiles": [{"Type": "Video"}], "CodecProfiles": [], "ContainerProfiles": [], "SubtitleProfiles": [],
             "TranscodingProfiles": [{"Type": "Video", "Container": "ts", "VideoCodec": "h264", "AudioCodec": "aac", "Protocol": "hls", "Context": "Streaming"}]}
    auth = f'MediaBrowser Client="{client}", Device="phone", DeviceId="check-{client.replace(" ", "-")}", Version="2.7.3"'
    def post(path, body, token=None):
        req = urllib.request.Request(A + path, data=json.dumps(body).encode(), method="POST",
                                     headers={"Content-Type": "application/json", "Authorization": auth + (f', Token="{token}"' if token else "")})
        with urllib.request.urlopen(req, timeout=60) as r:
            return json.load(r)
    if client not in tokens:  # one login per device: a second one would revoke the token inside the first URL
        tokens[client] = post("/Users/AuthenticateByName", {"Username": "admin", "Pw": PW})["AccessToken"]
    return post(f"/Items/{item}/PlaybackInfo", {"DeviceProfile": phone}, tokens[client])["MediaSources"][0]
PHONE = "Jellyfin for Android"
everything = call(A, "GET", "/Items?recursive=true&includeItemTypes=Movie&fields=Path", token=ta)["Items"]
remote = next(i["Id"] for i in everything if "/circle/" in i["Path"] and "Elephants Dream" in i["Name"])
local = next(i["Id"] for i in everything if "/circle/" not in i["Path"])
off = playback_as(PHONE, remote)
check(call(A, "GET", "/JellyShare/Settings", token=ta)["AndroidPhoneHls"] is False and off["TranscodingSubProtocol"] == "http",
      f"by default the Android phone app gets Jellyfin's own answer ({off['TranscodingSubProtocol']})")
try:
    call(A, "POST", "/JellyShare/Settings", {"PlaybackBaseUrl": "", "AndroidPhoneHls": True}, token=ta)
    on, web, own = playback_as(PHONE, remote), playback_as("Jellyfin Web", remote), playback_as(PHONE, local)
    check(on["TranscodingSubProtocol"] == "hls" and "master.m3u8" in on["TranscodingUrl"] and not on["SupportsDirectPlay"],
          f"with the setting on, the Android phone app gets a Remote title as HLS ({on['TranscodingSubProtocol']})")
    check(web["TranscodingSubProtocol"] == "http" and own["SupportsDirectPlay"], f"other apps and A's own titles are left alone ({web['TranscodingSubProtocol']}, {own['SupportsDirectPlay']})")
    streamed = subprocess.run(["podman", "exec", "jelly-a", "sh", "-c",
                               f"/usr/lib/jellyfin-ffmpeg/ffmpeg -v error -ss 3 -i 'http://localhost:8096{on['TranscodingUrl']}' -an -frames:v 5 -f framecrc - | grep -vc '^#'; "
                               "grep -hoE -- '-codec:v:0 [a-z0-9]+' $(ls -t /config/log/FFmpeg* | head -1) | head -1"],
                              capture_output=True, text=True, timeout=120).stdout.split("\n")
    check(streamed[:2] == ["5", "-codec:v:0 copy"], f"that HLS stream plays from the middle, and A copies the video instead of re-encoding it ({streamed})")
    call(A, "POST", "/JellyShare/Settings", {"PlaybackBaseUrl": ""}, token=ta)
    check(call(A, "GET", "/JellyShare/Settings", token=ta)["AndroidPhoneHls"] is True, "saving another setting keeps this one")
finally:
    call(A, "POST", "/JellyShare/Settings", {"PlaybackBaseUrl": "", "AndroidPhoneHls": False}, token=ta)

before = call(A, "GET", "/JellyShare/Settings", token=ta)["LastSync"]
status, _, _ = call(A, "POST", "/JellyShare/Sync", token=ta, raw=True)
for _ in range(30):
    time.sleep(1)
    after = call(A, "GET", "/JellyShare/Settings", token=ta)
    if after["LastSync"] != before and not after["SyncRunning"]:
        break
check(status == 202 and after["LastSync"] != before, f"Sync now runs a Sync ({status}, {before} -> {after['LastSync']})")

# ---- Add-a-Member wizard: the friend's Circle account made here, and the address check --------
libs = call(A, "GET", "/JellyShare/Wizard/Libraries", token=ta)
check([l["Name"] for l in libs] == ["My movies"], f"the wizard offers A's own libraries, never the Circle ones ({[l['Name'] for l in libs]})")
made = call(A, "POST", "/JellyShare/Wizard/CircleAccount", {"Friend": "Dave Été", "LibraryIds": [libs[0]["Id"]], "BitrateCapMbps": 4}, token=ta)
dave = next((u for u in call(A, "GET", "/Users", token=ta) if u["Name"] == "circle-dave-ete"), None)
pol = (dave or {}).get("Policy", {})
check(made["UserName"] == "circle-dave-ete" and dave is not None and not pol.get("IsAdministrator") and not pol.get("EnableAllFolders")
      and pol.get("EnabledFolders") == [libs[0]["Id"]] and pol.get("RemoteClientBitrateLimit") == 4_000_000
      and not pol.get("EnableContentDownloading") and not pol.get("EnableContentDeletion") and pol.get("EnableRemoteAccess"),
      f"the wizard makes a restricted Circle account with the chosen library and cap ({made['UserName']}, {pol.get('EnabledFolders')}, {pol.get('RemoteClientBitrateLimit')})")
expected = json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "circle_policy.json")))
unknown = sorted(k for k in pol if k not in expected["permissions"] and k not in expected["other_fields"])
wrong = sorted(f"{k}={pol.get(k)}" for k, v in expected["permissions"].items() if pol.get(k) != v)
check(not unknown and not wrong, f"the Circle account has exactly the reviewed permissions (new fields to review in circle_policy.json: {unknown}; differing: {wrong})")
dtok = call(A, "POST", "/Users/AuthenticateByName", {"Username": "circle-dave-ete", "Pw": made["Password"]})["AccessToken"]
seen = call(A, "GET", f"/Items?userId={dave['Id']}&recursive=true&includeItemTypes=Movie&fields=Path", token=dtok)["Items"]
check(seen and not any("/circle/" in (i.get("Path") or "") for i in seen), f"the friend logs in with the password shown and sees no Circle title ({len(seen)} movies)")
status, _, _ = call(A, "POST", "/JellyShare/Wizard/CircleAccount", {"Friend": "Dave Été", "LibraryIds": [libs[0]["Id"]], "BitrateCapMbps": 0}, token=ta, raw=True)
check(status == 409, f"the wizard refuses to make the same account twice ({status})")
def links():
    return {l["Friend"]: (l["Shared"], l["Connected"]) for l in call(A, "GET", "/JellyShare/Wizard/Links", token=ta)}
now = links()
check(now.get("dave-ete") == (True, False) and now.get("bob") == (False, True),
      f"a friend shared with waits to be connected, and a Member without an account here shows as not shared back ({now})")
renewed = call(A, "POST", "/JellyShare/Wizard/CircleAccount/Password", {"Name": "dave-ete"}, token=ta)
old_pw, _, _ = call(A, "POST", "/Users/AuthenticateByName", {"Username": "circle-dave-ete", "Pw": made["Password"]}, raw=True)
new_pw, _, _ = call(A, "POST", "/Users/AuthenticateByName", {"Username": "circle-dave-ete", "Pw": renewed["Password"]}, raw=True)
check(old_pw == 401 and new_pw == 200, f"a new password replaces the lost one (old {old_pw}, new {new_pw})")
status, _, _ = call(A, "POST", "/JellyShare/Wizard/CircleAccount/Password", {"Name": "nobody"}, token=ta, raw=True)
check(status == 404, f"no password is made for a friend without an account ({status})")
call(A, "POST", f"/Users/{dave['Id']}/Policy", {**pol, "IsDisabled": True}, token=ta)
now = links()
check("dave-ete" not in now, f"a disabled Circle account no longer counts as shared ({now})")
call(A, "DELETE", f"/Users/{dave['Id']}", token=ta, raw=True)
found = call(A, "POST", "/JellyShare/Wizard/Probe", {"BaseUrl": "http://jelly-b:8096"}, token=ta)
check(found["Answers"] and found["Version"], f"the address check finds B's Jellyfin ({found})")
none = call(A, "POST", "/JellyShare/Wizard/Probe", {"BaseUrl": "http://jelly-nowhere:8096"}, token=ta)
check(not none["Answers"] and none["Reason"], f"the address check says why nothing answers ({none})")

# ---- Two owners: deduplication, fallback when one is offline, removing a Member --------------
from setup import C
def loopback(key, port=8096):
    """Fetches the first bytes of a Play URL from inside A, as A's own media pipeline does."""
    return loopback_url(f"http://localhost:{port}/JellyShare/Play/{key}?s={SECRET}")
def loopback_url(url):
    out = subprocess.run(["podman", "exec", "jelly-a", "sh", "-c",
                          f"curl -s -m 60 -r 0-3 -o /tmp/js.bin -w '%{{http_code}}' '{url}'; echo; od -An -tx1 -N4 /tmp/js.bin"],
                         capture_output=True, text=True).stdout.split("\n")
    return int(out[0] or 0), "".join(out[1].split()) if len(out) > 1 else ""
def version_strm(prefix):
    """The .strm of the version whose file name starts with prefix, and the Play URL it holds."""
    path = next(p for p in strm_list() if os.path.basename(p).startswith(prefix))
    return os.path.basename(path), open(os.path.join(data, path)).read().strip()
def index():
    return json.load(open(os.path.join(data, "plugins/Jellyfin.Plugin.JellyShare/index.json")))
def member(name):
    return next((m for m in call(A, "GET", "/JellyShare/Members", token=ta) if m["Name"] == name), None)

# Bitrate limit: with no cap, a file above the 8 Mbit/s DeviceProfile default must still be relayed as is.
code, head = loopback("movie-tmdb-9761")
check(code in (200, 206) and head == "1a45dfa3",
      f"with no cap, a 12 Mbit/s file is relayed raw, not transcoded by the owner ({code}, first bytes {head})")
# Several versions of one title: under a 5 Mbit/s cap the 12 Mbit/s version would be transcoded, the 360p one plays as is.
set_cap(5_000_000)
try:
    code, head = loopback("movie-tmdb-9761")
    check(code in (200, 206) and head == "1a45dfa3",
          f"of two versions, the one under the cap is relayed raw instead of transcoding the other ({code}, first bytes {head})")
finally:
    set_cap(0)

def answers(base):
    try:
        urllib.request.urlopen(base + "/System/Info/Public", timeout=3)
        return True
    except Exception:
        return False

tc, _ = login(C, "admin")
movies_c = library(C, tc, "Movies", "movies", "/media/movies")
call(C, "POST", "/Library/Refresh", token=tc)
user(C, tc, "circle-a", [movies_c])
for _ in range(150):
    films = call(C, "GET", "/Items?recursive=true&includeItemTypes=Movie&fields=ProviderIds", token=tc)["Items"]
    if len(films) >= 2 and all("Tmdb" in f.get("ProviderIds", {}) for f in films):
        break
    time.sleep(2)
call(A, "POST", "/JellyShare/Members", {"Name": "carol", "BaseUrl": "http://jelly-c:8096", "UserName": "circle-a", "Password": PW}, token=ta)
for _ in range(60):  # what the Circle account sees can lag behind C's own index on a fresh server
    if (call(A, "POST", "/JellyShare/Members/carol/Check", token=ta).get("Titles") or 0) >= 2:
        break
    time.sleep(2)
run_sync()
names = [os.path.basename(x) for x in strm_list()]
check(names.count("Big Buck Bunny (2008) [tmdbid-10378].strm") == 1, "a title two owners have is listed once")
check("Cosmos Laundromat (2015) [tmdbid-358332].strm" in names, "carol's own title is listed")
check(sorted(c["Member"] for c in index()["movie-tmdb-10378"]) == ["bob", "carol"], f"both owners are kept as Copies ({index()['movie-tmdb-10378']})")
check((member("carol") or {}).get("Status") == "Reachable", "carol shows online")
# Choosing a version: next to the automatic .strm, one .strm per owner's file, which Jellyfin lists as versions.
bbb = sorted(n for n in names if n.startswith("Big Buck Bunny (2008) [tmdbid-10378] - "))
check(len(bbb) == 2 and bbb[0].startswith("Big Buck Bunny (2008) [tmdbid-10378] - bob") and bbb[1].startswith("Big Buck Bunny (2008) [tmdbid-10378] - carol"),
      f"a title two owners have gets one version per owner ({bbb})")
listed_circle_items()
item = next(i for i in call(A, "GET", "/Items?recursive=true&includeItemTypes=Movie&fields=MediaSources,Path", token=ta)["Items"]
            if (i.get("Path") or "").endswith("Big Buck Bunny (2008) [tmdbid-10378].strm"))
sources = [m.get("Name") for m in item.get("MediaSources", [])]
check(len(sources) == 3 and sources[0] == "Big Buck Bunny (2008) [tmdbid-10378]" and any(n.startswith("bob") for n in sources) and any(n.startswith("carol") for n in sources),
      f"A's Big Buck Bunny is one item offering the automatic choice first, then each owner's version ({sources})")
_, carol_url = version_strm("Big Buck Bunny (2008) [tmdbid-10378] - carol")
_, bob_url = version_strm("Big Buck Bunny (2008) [tmdbid-10378] - bob")
code, head = loopback_url(carol_url)
check(code in (200, 206) and head == "1a45dfa3", f"carol's version plays ({code}, {head})")

subprocess.run(["podman", "stop", "-t", "2", "jelly-b"], check=True, capture_output=True)
try:
    run_sync()
    names = [os.path.basename(x) for x in strm_list()]
    check((member("bob") or {}).get("Status") == "Offline", f"bob shows offline ({member('bob')})")
    check("Elephants Dream (2006) [tmdbid-9761].strm" in names, "an offline owner's titles stay listed")
    code, head = loopback("movie-tmdb-10378")
    check(code in (200, 206) and head == "1a45dfa3", f"with bob offline, Big Buck Bunny plays from carol ({code}, {head})")
    code, _ = loopback_url(bob_url)
    check(code == 503, f"bob's version, chosen on purpose, gives a 503 while bob is offline instead of playing carol's ({code})")
    code, _ = loopback("movie-tmdb-9761")
    check(code == 503, f"a title only bob has gives a clear 503 while bob is offline ({code})")
    check(call(A, "POST", "/JellyShare/Members/bob/Check", token=ta)["Status"] == "Offline", "Check now sees bob offline")
finally:
    subprocess.run(["podman", "start", "jelly-b"], check=True, capture_output=True)
    for _ in range(60):
        if answers(B):
            break
        time.sleep(2)

call(A, "DELETE", "/JellyShare/Members/carol", token=ta)
run_sync()
names = [os.path.basename(x) for x in strm_list()]
check("Cosmos Laundromat (2015) [tmdbid-358332].strm" not in names and member("carol") is None,
      "removing carol drops her titles at the next Sync")
check([c["Member"] for c in index()["movie-tmdb-10378"]] == ["bob"], "Big Buck Bunny is left with bob's Copy only")
left = listed_circle_items("Movie")
check("Cosmos Laundromat" not in left and "Big Buck Bunny" in left, f"A's library no longer lists carol's own title ({left})")

# ---- An owner's Catalog that suddenly loses more than half its titles -------------------------
folders_b = {f["Name"]: f["ItemId"] for f in call(B, "GET", "/Library/VirtualFolders", token=tb)}
before_drop = strm_list()
user(B, tb, "circle-a", [folders_b["Shows"]])  # B unticks Movies for the Circle account: only the 2 episodes are left
try:
    run_sync()
    held = member("bob")
    check(strm_list() == before_drop and re.search(r"dropped from \d+ to 2 titles", held.get("Reason") or "") is not None,
          f"a sharp drop is held for one Sync, with the reason shown ({held.get('Reason')})")
    run_sync()
    check(len(strm_list()) < len(before_drop) and not member("bob").get("Reason"), "the next Sync that sees the same drop applies it")
finally:
    user(B, tb, "circle-a", [folders_b["Movies"], folders_b["Shows"]])
run_sync()
check(strm_list() == before_drop, "titles come back once the owner restores access")

# ---- The owner limits the Circle account to one session ------------------------------------------
# A relays every stream under its one token, and re-logging from the same device replaces the session.
lim = call(B, "GET", f"/Users/{cuid}", token=tb)["Policy"]
lim["MaxActiveSessions"] = 1
call(B, "POST", f"/Users/{cuid}/Policy", lim, token=tb)
try:
    status, _, _ = call(A, "POST", "/JellyShare/Members", {"Name": "bob", "BaseUrl": "http://jelly-b:8096", "UserName": "circle-a", "Password": PW}, token=ta, raw=True)
    two = subprocess.run(["podman", "exec", "jelly-a", "sh", "-c",
                          "for i in 1 2; do curl -s -m 4 --limit-rate 1M -o /dev/null -w '%{http_code} %{size_download}\\n' "
                          f"'http://localhost:8096/JellyShare/Play/movie-tmdb-9761?s={SECRET}' & done; wait"], capture_output=True, text=True).stdout.split()
    check(status == 200 and two[0::2] == ["200", "200"] and all(int(n) > 1_000_000 for n in two[1::2]),
          f"with Maximum active sessions = 1, logging in again works and two viewers stream at once ({status}, {two})")
finally:
    lim["MaxActiveSessions"] = 0
    call(B, "POST", f"/Users/{cuid}/Policy", lim, token=tb)

# ---- The owner's Home server moves to a new address -----------------------------------------------
b_ip = subprocess.run(["podman", "inspect", "jelly-b", "--format", "{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}"],
                      capture_output=True, text=True).stdout.strip()
def move_bob(url):
    return call(A, "POST", "/JellyShare/Members/bob/Address", {"BaseUrl": url}, token=ta, raw=True)
try:
    status, _, _ = move_bob(f"http://{b_ip}:8096")
    run_sync()
    code, head = loopback("movie-tmdb-9761")
    check(status == 200 and member("bob")["BaseUrl"] == f"http://{b_ip}:8096/" and strm_list() == before_drop and code in (200, 206),
          f"a new address is taken without the password, titles stay and play ({status}, {member('bob')['BaseUrl']}, {code})")
    status, _, body = move_bob("http://jelly-b:9999")
    check(status == 400 and member("bob")["BaseUrl"] == f"http://{b_ip}:8096/", f"an address where nothing answers is refused ({status}, {body[:80]!r})")
    t0 = time.time()
    status, _, body = move_bob("http://10.255.255.1:8096")  # an address where packets are lost
    check(status == 400 and time.time() - t0 < 15 and b"No Jellyfin answered" in body, f"a silent address is refused quickly ({status}, {time.time() - t0:.0f} s, {body[:90]!r})")
    status, _, body = move_bob("http://jelly-c:8096")
    check(status == 400 and b"log in again" in body, f"another Jellyfin, which does not know the token, is refused ({status}, {body[:80]!r})")
finally:
    move_bob("http://jelly-b:8096")

# ---- A playback address set by hand -----------------------------------------------------------
bbb_strm = os.path.join(data, [x for x in strm_list() if "Big Buck Bunny" in x][0])
call(A, "POST", "/JellyShare/Settings", {"PlaybackBaseUrl": "http://127.0.0.1:8096/"}, token=ta)
try:
    run_sync()
    check(open(bbb_strm).read().startswith("http://127.0.0.1:8096/JellyShare/Play/"), "a playback address set by hand goes into the .strm files")
finally:
    call(A, "POST", "/JellyShare/Settings", {"PlaybackBaseUrl": ""}, token=ta)
    run_sync()

# ---- A on a non-default HTTP port -------------------------------------------------------------
A2 = "http://localhost:18099"
def move_a(port, base):
    net = call(base, "GET", "/System/Configuration/network", token=ta)
    net["InternalHttpPort"] = port
    call(base, "POST", "/System/Configuration/network", net, token=ta)
    subprocess.run(["podman", "restart", "jelly-a"], check=True, capture_output=True)
move_a(8099, A)
try:
    wait(A2)
    s2 = call(A2, "GET", "/JellyShare/Settings", token=ta)
    check(s2["EffectivePlaybackBaseUrl"] == "http://localhost:8099", f"on port 8099 the playback address follows ({s2['EffectivePlaybackBaseUrl']})")
    call(A2, "POST", f"/ScheduledTasks/Running/{task['Id']}", token=ta)
    for _ in range(60):
        time.sleep(1)
        if call(A2, "GET", f"/ScheduledTasks/{task['Id']}", token=ta)["State"] == "Idle":
            break
    check(open(bbb_strm).read().startswith("http://localhost:8099/JellyShare/Play/"), "on port 8099 the .strm files point to 8099")
    code, head = loopback("movie-tmdb-10378", 8099)
    check(code in (200, 206) and head == "1a45dfa3", f"on port 8099 a Remote title plays ({code}, {head})")
finally:
    move_a(8096, A2)
    wait(A)
run_sync()
check(open(bbb_strm).read().startswith("http://localhost:8096/JellyShare/Play/"), "back on 8096 the .strm files follow")

# ---- The owner renames a title: the viewer keeps its watch state -------------------------------
# The new name moves the .strm to a new path, so A makes a new item. Jellyfin 12.4 carries the user data over through
# the title's provider id; this guards that behaviour across Jellyfin upgrades.
vtok, _ = login(A, "viewer")
def elephants():
    items = call(A, "GET", f"/Items?userId={vid}&recursive=true&includeItemTypes=Movie&fields=Path", token=vtok)["Items"]
    return [i for i in items if "/circle/" in (i.get("Path") or "") and "tmdbid-9761" in i["Path"]]
def name_on_b(name, lock):
    bid = [u for u in call(B, "GET", "/Users", token=tb) if u["Name"] == "admin"][0]["Id"]
    it = [i for i in call(B, "GET", f"/Items?userId={bid}&recursive=true&includeItemTypes=Movie&fields=ProviderIds", token=tb)["Items"]
          if i.get("ProviderIds", {}).get("Tmdb") == "9761"][0]
    full = call(B, "GET", f"/Users/{bid}/Items/{it['Id']}", token=tb)
    full.update(Name=name, LockData=lock)
    call(B, "POST", f"/Items/{it['Id']}", full, token=tb, raw=True)
def settled(pred):
    for _ in range(90):
        found = elephants()
        if pred(found):
            return found
        time.sleep(1)
    return found
ed = elephants()[0]
call(A, "POST", f"/UserItems/{ed['Id']}/UserData?userId={vid}", {"PlaybackPositionTicks": 1_234_000_000, "IsFavorite": True}, token=vtok)
# A name A never saw: a path A saw before can bring back the user data it had then (see docs/design.md).
new_name = f"Elephants Dream Renamed {int(time.time())}"
name_on_b(new_name, True)
try:
    run_sync()
    moved = settled(lambda f: len(f) == 1 and new_name in f[0]["Path"])
    ud = moved[0]["UserData"] if len(moved) == 1 else {}
    check(len(moved) == 1 and moved[0]["Id"] != ed["Id"] and new_name in moved[0]["Path"]
          and ud.get("IsFavorite") and ud.get("PlaybackPositionTicks") == 1_234_000_000,
          f"a title the owner renames keeps the viewer's favourite and resume position ({[(m['Path'][-60:], m['UserData'].get('IsFavorite'), m['UserData'].get('PlaybackPositionTicks')) for m in moved]})")
finally:
    name_on_b("Elephants Dream", False)
run_sync()
back = settled(lambda f: len(f) == 1 and "Renamed" not in f[0]["Path"])
check(len(back) == 1 and "Renamed" not in back[0]["Path"] and back[0]["UserData"].get("IsFavorite"),
      f"renamed back, it still has the watch state ({[(b['Path'][-50:], b['UserData'].get('IsFavorite')) for b in back]})")

# ---- No trickplay images for Remote titles ------------------------------------------------------
# Jellyfin skips .strm items when it makes trickplay images (video.IsShortcut in TrickplayManager). If a version stopped
# skipping them, every viewer's server would read whole files from the owners. A's own Sintel is the control: with the
# same settings it gets its images, so the check cannot pass because nothing ran. Sintel lasts 5 s, so the interval is
# set to 1 s for the check. (Chapter images rely on the same skip in ChapterManager, but this media gives no control:
# extracting Sintel's chapter images fails.)
def trickplay(on, interval):
    for f in call(A, "GET", "/Library/VirtualFolders", token=ta):
        options = f["LibraryOptions"]
        options["EnableTrickplayImageExtraction"] = on
        call(A, "POST", "/Library/VirtualFolders/LibraryOptions", {"Id": f["ItemId"], "LibraryOptions": options}, token=ta, raw=True)
    config = call(A, "GET", "/System/Configuration", token=ta)
    previous = config["TrickplayOptions"]["Interval"]
    config["TrickplayOptions"]["Interval"] = interval
    call(A, "POST", "/System/Configuration", config, token=ta, raw=True)
    return previous
previous_interval = trickplay(True, 1000)
try:
    tp = next(t for t in call(A, "GET", "/ScheduledTasks", token=ta) if t["Key"].lower() == "refreshtrickplayimages")
    call(A, "POST", f"/ScheduledTasks/Running/{tp['Id']}", token=ta, raw=True)
    time.sleep(1)
    for _ in range(300):
        if call(A, "GET", f"/ScheduledTasks/{tp['Id']}", token=ta)["State"] == "Idle":
            break
        time.sleep(1)
    admin_id = [u for u in call(A, "GET", "/Users", token=ta) if u["Name"] == "admin"][0]["Id"]
    made = {("/circle/" in i["Path"], i["Name"]): bool(i.get("Trickplay"))
            for i in call(A, "GET", f"/Items?userId={admin_id}&recursive=true&includeItemTypes=Movie,Episode&fields=Trickplay,Path", token=ta)["Items"]}
    check(made.get((False, "Sintel")) and any(remote for remote, _ in made) and not any(v for (remote, _), v in made.items() if remote),
          f"no trickplay images for Remote titles, while A's own title gets them ({sorted((n, 'Remote' if r else 'own', v) for (r, n), v in made.items())})")
finally:
    trickplay(False, previous_interval)

# ---- Jellyfin restarted in the middle of a Sync -------------------------------------------------
expected = strm_list()
call(A, "POST", f"/ScheduledTasks/Running/{task['Id']}", token=ta)
time.sleep(0.3)
subprocess.run(["podman", "restart", "-t", "0", "jelly-a"], check=True, capture_output=True)
wait(A)
run_sync()
leftovers = [f for d, _, fs in os.walk(os.path.join(data, "plugins/Jellyfin.Plugin.JellyShare")) for f in fs if f.endswith(".tmp")]
check(strm_list() == expected and not leftovers, f"a Sync cut by a restart leaves no damage ({len(strm_list())} .strm, {leftovers})")

print(f"\n{'ALL PASSED' if not failures else str(len(failures)) + ' FAILED'}")
sys.exit(1 if failures else 0)
