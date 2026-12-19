"""Records the answers of a real Jellyfin to every call MemberClient makes, for the HTTP contract tests
(tests/JellyShare.Core.Tests/ContractTests.cs). The owner is C of the test environment, as tests/integration/playback.sh
leaves it (run that first): its Circle account sees Tears of Steel and four Severance episodes, and episode 3 has an intro marker.

argv: spike folder, output folder (e.g. tests/JellyShare.Core.Tests/Contract/12.4).
The token, the only secret in the answers, is replaced with "recorded-token".
"""
import json, os, sys, urllib.parse

sys.path.insert(0, sys.argv[1])
from setup import C, PW, call, library, login, user, wait  # spike helpers
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "../integration"))
from markers import seed_intro

OUT = sys.argv[2]
NO_LIMIT = 1_000_000_000
TEXT = ["srt", "subrip", "ass", "ssa", "vtt", "webvtt", "mov_text"]
IMAGE = ["pgssub", "pgs", "dvdsub", "dvbsub", "vobsub"]
# MemberClient.RelayProfile, so the owner decides as it would for the plugin.
RELAY = {
    "Name": "Jelly Share relay", "MaxStreamingBitrate": NO_LIMIT, "MaxStaticBitrate": NO_LIMIT,
    "DirectPlayProfiles": [{"Type": "Video"}],
    "TranscodingProfiles": [{"Type": "Video", "Container": "ts", "VideoCodec": "h264", "AudioCodec": "aac", "Protocol": "hls",
                             "Context": "Streaming", "BreakOnNonKeyFrames": False}],
    "ContainerProfiles": [], "CodecProfiles": [],
    "SubtitleProfiles": [{"Format": f, "Method": "External"} for f in TEXT] + [{"Format": f, "Method": "Embed"} for f in TEXT + IMAGE],
}

wait(C)
# sync.sh gives the same account other libraries: point it back at the Playback ones (library() and user() are idempotent).
tc, _ = login(C, "admin")
user(C, tc, "circle-a", [library(C, tc, "Playback movies", "movies", "/media/playback/movies"),
                         library(C, tc, "Playback shows", "tvshows", "/media/playback/shows")])
auth = call(C, "POST", "/Users/AuthenticateByName", {"Username": "circle-a", "Pw": PW})
tok, uid = auth["AccessToken"], auth["User"]["Id"]
files = {"auth.json": auth}

def items(types):
    q = urllib.parse.urlencode({"userId": uid, "recursive": "true", "includeItemTypes": types, "fields": "ProviderIds,MediaStreams",
                                "enableImages": "false", "enableUserData": "false", "startIndex": 0, "limit": 500})
    return call(C, "GET", f"/Items?{q}", token=tok)

files["me.json"] = call(C, "GET", "/Users/Me", token=tok)
files["series.json"] = items("Series")
files["items.json"] = items("Movie,Episode")
movie = next(i for i in files["items.json"]["Items"] if i["Name"].startswith("Tears of Steel"))
e3 = next(i for i in files["items.json"]["Items"] if i.get("ParentIndexNumber") == 1 and i.get("IndexNumber") == 3)

def playback(bitrate):
    return call(C, "POST", f"/Items/{movie['Id']}/PlaybackInfo?userId={uid}",
                {"DeviceProfile": RELAY, "MaxStreamingBitrate": bitrate, "AutoOpenLiveStream": False}, token=tok)

files["playback-direct.json"] = playback(NO_LIMIT)
over = playback(100_000)
files["playback-transcode.json"] = over
master_path = over["MediaSources"][0]["TranscodingUrl"]
master = call(C, "GET", master_path, token=tok, raw=True)[2].decode()
variant = next(l.strip() for l in master.splitlines() if l.strip() and not l.startswith("#"))
base = master_path.split("?")[0].rsplit("/", 1)[0]
variant_text = call(C, "GET", f"{base}/{variant}", token=tok, raw=True)[2].decode()
call(C, "DELETE", f"/Videos/ActiveEncodings?deviceId=spike-1&playSessionId={over['PlaySessionId']}", token=tok, raw=True)
seed_intro(sys.argv[1], "c", e3["Id"])  # C drops it again whenever it refreshes the episode
files["segments.json"] = call(C, "GET", f"/MediaSegments/{e3['Id']}", token=tok)
files["ids.json"] = {"Movie": movie["Id"], "Episode3": e3["Id"], "Server": call(C, "GET", "/System/Info/Public")["Version"]}

os.makedirs(OUT, exist_ok=True)
def save(name, text):
    with open(os.path.join(OUT, name), "w") as f:
        f.write(text.replace(tok, "recorded-token"))

for name, body in files.items():
    save(name, json.dumps(body, indent=1, sort_keys=True) + "\n")
save("master.m3u8", master)
save("variant.m3u8", variant_text)
print(f"Recorded {len(files) + 2} answers of Jellyfin {files['ids.json']['Server']} into {OUT}")
