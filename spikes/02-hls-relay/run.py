"""Spike 02 (throwaway): can the viewer's server (A) use the owner's (B) HLS VOD playlist as a .strm source,
and does it then know the duration and allow seeking?"""
import os, sys, time, urllib.parse, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
SPIKE1 = os.path.join(HERE, "..", "01-forced-relay")
sys.path.insert(0, SPIKE1)
from setup import A, B, call, login, library, PROFILE  # noqa: E402

ta, _ = login(A, "admin"); tb, _ = login(B, "admin")
ct, cu = login(B, "circle-a")
item = [i for i in call(B, "GET", f"/Items?userId={cu}&recursive=true&includeItemTypes=Movie", token=ct)["Items"] if os.environ.get("TITLE", "Big Buck") in i["Name"]][0]

# 1. Ask B for an HLS VOD transcode under a low cap, as A's plugin would.
hls_profile = {"Name": "relay-hls", "DirectPlayProfiles": [],
               "TranscodingProfiles": [{"Type": "Video", "Container": "ts", "VideoCodec": "h264", "AudioCodec": "aac",
                                        "Protocol": "hls", "Context": "Streaming", "BreakOnNonKeyFrames": False}],
               "ContainerProfiles": [], "CodecProfiles": [], "SubtitleProfiles": []}
pi = call(B, "POST", f"/Items/{item['Id']}/PlaybackInfo?userId={cu}",
          {"DeviceProfile": hls_profile, "MaxStreamingBitrate": 200_000, "AutoOpenLiveStream": False}, token=ct)
ms = pi["MediaSources"][0]
master = ms["TranscodingUrl"]
print("B transcoding url:", master[:90])
master_body = urllib.request.urlopen(B + master + ("" if "ApiKey=" in master else f"&ApiKey={ct}"), timeout=30).read().decode()
variant = [l for l in master_body.splitlines() if l and not l.startswith("#")][0]
main_url = urllib.parse.urljoin(B + master, variant)
main_body = urllib.request.urlopen(main_url, timeout=60).read().decode()
print("B main playlist:", main_body.count("#EXTINF"), "segments, ENDLIST:", "#EXT-X-ENDLIST" in main_body, "| type:",
      [l for l in main_body.splitlines() if "PLAYLIST-TYPE" in l])

# 2. A .strm on A pointing straight at B's main playlist (inside the podman network).
in_net = main_url.replace(B, "http://jelly-b:8096")
d = os.path.join(SPIKE1, "media/a/hlstest/HLS " + os.environ.get("TITLE", "Big Buck") + " (2008)")
os.makedirs(d, exist_ok=True)
with open(os.path.join(d, "HLS " + os.environ.get("TITLE", "Big Buck") + " (2008).strm"), "w") as f:
    f.write(in_net + "\n")
lib = library(A, ta, "HLS test", "movies", "/media/hlstest")
call(A, "POST", "/Library/Refresh", token=ta)
for _ in range(60):
    found = [i for i in call(A, "GET", "/Items?recursive=true&includeItemTypes=Movie&fields=Path", token=ta)["Items"] if "hlstest" in (i.get("Path") or "") and os.environ.get("TITLE", "Big Buck") in i["Path"]]
    if found:
        break
    time.sleep(2)
a_item = found[0]
admin_id = [u for u in call(A, "GET", "/Users", token=ta) if u["Name"] == "admin"][0]["Id"]
pol = call(A, "GET", f"/Users/{admin_id}", token=ta)["Policy"]
pol["ForceRemoteSourceTranscoding"] = True
call(A, "POST", f"/Users/{admin_id}/Policy", pol, token=ta)

# 3. What does A make of it?
api = call(A, "POST", f"/Items/{a_item['Id']}/PlaybackInfo?userId={admin_id}",
           {"DeviceProfile": PROFILE, "MaxStreamingBitrate": 120_000_000, "AutoOpenLiveStream": True}, token=ta)
src = api["MediaSources"][0]
print("A source: RunTimeTicks", src.get("RunTimeTicks"), "| container", src.get("Container"), "| streams",
      [(s["Type"], s.get("Codec")) for s in src.get("MediaStreams", [])])
url = A + src["TranscodingUrl"]
body = urllib.request.urlopen(url, timeout=30).read().decode()
variant = [l for l in body.splitlines() if l and not l.startswith("#")][0]
print("A master points to:", variant.split("?")[0])
t = time.time()
a_main = urllib.request.urlopen(urllib.parse.urljoin(url, variant), timeout=60).read().decode()
segs = [l for l in a_main.splitlines() if l and not l.startswith("#")]
print(f"A variant playlist in {time.time()-t:.1f}s: {len(segs)} segments, ENDLIST: {'#EXT-X-ENDLIST' in a_main}")
# Seek: ask for the LAST segment first, as a player jumping ahead would.
t = time.time()
seg = urllib.request.urlopen(urllib.parse.urljoin(url, segs[len(segs) * 2 // 3]), timeout=120).read()
print(f"A segment at 2/3 (seek) -> {len(seg)} bytes in {time.time()-t:.1f}s, first byte {seg[:1].hex()}")
