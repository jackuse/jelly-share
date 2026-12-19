"""Throwaway spike: configure A and B, create the Circle account on B and a .strm on A,
then dump what A's PlaybackInfo tells a client about the Remote title."""
import json, os, sys, time, urllib.request, urllib.error, urllib.parse

A, B, C = "http://localhost:18096", "http://localhost:18097", "http://localhost:18098"
HERE = os.path.dirname(os.path.abspath(__file__))
PW = "spike-pass"

def hdr(token=None):
    v = 'MediaBrowser Client="spike", Device="spike", DeviceId="spike-1", Version="0.1"'
    return v + (f', Token="{token}"' if token else "")

class Loading(Exception):
    """The server is still starting: it dropped the connection or answered 503."""

def call(base, method, path, body=None, token=None, raw=False):
    # A server that just (re)started answers /System/Info/Public before it accepts other calls: retry those.
    for _ in range(60):
        try:
            return _call(base, method, path, body, token, raw)
        except Loading:
            time.sleep(2)
    return _call(base, method, path, body, token, raw)

def _call(base, method, path, body=None, token=None, raw=False):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(base + path, data=data, method=method)
    req.add_header("Authorization", hdr(token))
    if data is not None:
        req.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            out = r.read()
            if raw:
                return r.status, dict(r.headers), out
            return json.loads(out) if out else None
    except urllib.error.HTTPError as e:
        if e.code == 503 and not raw:
            raise Loading() from e
        if raw:
            return e.code, dict(e.headers), e.read()
        raise RuntimeError(f"{method} {base}{path} -> {e.code} {e.read()[:300]!r}")
    except (ConnectionError, urllib.error.URLError) as e:
        raise Loading() from e

def wait(base):
    for _ in range(120):
        try:
            urllib.request.urlopen(base + "/System/Info/Public", timeout=3)
            return
        except Exception:
            time.sleep(2)
    sys.exit(f"{base} never came up")

def wizard(base):
    if call(base, "GET", "/System/Info/Public").get("StartupWizardCompleted"):
        return
    call(base, "POST", "/Startup/Configuration",
         {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"})
    call(base, "GET", "/Startup/User")
    call(base, "POST", "/Startup/User", {"Name": "admin", "Password": PW})
    call(base, "POST", "/Startup/RemoteAccess", {"EnableRemoteAccess": True})
    call(base, "POST", "/Startup/Complete")

def login(base, name):
    r = call(base, "POST", "/Users/AuthenticateByName", {"Username": name, "Pw": PW})
    return r["AccessToken"], r["User"]["Id"]

def library(base, tok, name, ctype, path):
    existing = call(base, "GET", "/Library/VirtualFolders", token=tok)
    for f in existing:
        if f["Name"] == name:
            return f["ItemId"]
    q = urllib.parse.urlencode({"name": name, "collectionType": ctype, "paths": path, "refreshLibrary": "true"})
    call(base, "POST", f"/Library/VirtualFolders?{q}", {"LibraryOptions": {}}, token=tok)
    return library(base, tok, name, ctype, path)

def user(base, tok, name, folder_ids):
    users = {u["Name"]: u for u in call(base, "GET", "/Users", token=tok)}
    u = users.get(name) or call(base, "POST", "/Users/New", {"Name": name, "Password": PW}, token=tok)
    pol = call(base, "GET", f"/Users/{u['Id']}", token=tok)["Policy"]
    pol.update({"IsAdministrator": False, "EnableAllFolders": False, "EnabledFolders": folder_ids})
    call(base, "POST", f"/Users/{u['Id']}/Policy", pol, token=tok)
    return u["Id"]

def find_movie(base, tok, uid):
    for _ in range(60):
        r = call(base, "GET", f"/Items?userId={uid}&recursive=true&includeItemTypes=Movie&fields=Path,MediaSources", token=tok)
        if r["Items"]:
            return r["Items"][0]
        time.sleep(2)
    sys.exit(f"no movie found on {base}")

def refresh(base, tok):
    call(base, "POST", "/Library/Refresh", token=tok)

PROFILE = {  # a web-browser-like profile: plays mp4/mkv with h264+aac directly
    "MaxStreamingBitrate": 120_000_000,
    "DirectPlayProfiles": [{"Type": "Video", "Container": "mp4,mkv,webm", "VideoCodec": "h264", "AudioCodec": "aac,mp3,opus"}],
    "TranscodingProfiles": [{"Type": "Video", "Container": "ts", "VideoCodec": "h264", "AudioCodec": "aac",
                             "Protocol": "hls", "Context": "Streaming"}],
    "ContainerProfiles": [], "CodecProfiles": [], "SubtitleProfiles": [],
}

def main():
    wait(A); wait(B); wait(C)
    wizard(A); wizard(B); wizard(C)
    ta, _ = login(A, "admin"); tb, _ = login(B, "admin")

    # B: owner side, Circle account for A.
    lib_b = library(B, tb, "Movies", "movies", "/media/movies")
    circle_uid = user(B, tb, "circle-a", [lib_b])
    circle_tok, _ = login(B, "circle-a")
    movie_b = find_movie(B, circle_tok, circle_uid)
    print("B item as seen by circle-a:", movie_b["Id"], movie_b["Name"])

    variants = {
        # 1: URL only resolvable inside the podman network (A can reach it, the host/clients cannot).
        "b-direct": f"http://jelly-b:8096/Videos/{movie_b['Id']}/stream?static=true&ApiKey={circle_tok}",
    }
    os.makedirs(os.path.join(HERE, "media/a/circle"), exist_ok=True)
    for key, url in variants.items():
        d = os.path.join(HERE, "media/a/circle", f"Spike {key} (2024)")
        os.makedirs(d, exist_ok=True)
        with open(os.path.join(d, f"Spike {key} (2024).strm"), "w") as f:
            f.write(url + "\n")

    lib_a = library(A, ta, "Circle movies", "movies", "/media/circle")
    refresh(A, ta)
    viewer_uid = user(A, ta, "viewer", [lib_a])
    vtok, _ = login(A, "viewer")
    item = find_movie(A, vtok, viewer_uid)
    print("A item:", item["Id"], item["Name"], item.get("Path"))

    pi = call(A, "POST", f"/Items/{item['Id']}/PlaybackInfo?userId={viewer_uid}",
              {"DeviceProfile": PROFILE, "MaxStreamingBitrate": 120_000_000, "AutoOpenLiveStream": True},
              token=vtok)
    keys = ["Id", "Protocol", "Path", "IsRemote", "SupportsDirectPlay", "SupportsDirectStream",
            "SupportsTranscoding", "TranscodingUrl", "RequiredHttpHeaders", "Container", "MediaStreams"]
    for ms in pi["MediaSources"]:
        print(json.dumps({k: ms.get(k) for k in keys}, indent=1)[:2500])

    # Does A relay the bytes server-side when a client asks A for the stream?
    ms = pi["MediaSources"][0]
    q = urllib.parse.urlencode({"static": "true", "mediaSourceId": ms["Id"], "ApiKey": vtok})
    req = urllib.request.Request(f"{A}/Videos/{item['Id']}/stream?{q}", headers={"Range": "bytes=0-1023"})
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            print("A /stream relay:", r.status, r.headers.get("Content-Type"), r.headers.get("Content-Range"), len(r.read()), "bytes")
    except urllib.error.HTTPError as e:
        print("A /stream relay FAILED:", e.code, e.read()[:200])

    json.dump({"viewer_token": vtok, "item": item["Id"], "media_source": ms}, open(os.path.join(HERE, "last-run.json"), "w"), indent=1)

if __name__ == "__main__":
    main()
