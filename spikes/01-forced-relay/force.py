"""Spike step 2: toggle ForceRemoteSourceTranscoding on the viewer and re-check PlaybackInfo."""
import json, sys, urllib.parse
sys.path.insert(0, ".")
from setup import A, call, login, PROFILE

ta, _ = login(A, "admin")
vid = [u for u in call(A, "GET", "/Users", token=ta) if u["Name"] == "viewer"][0]["Id"]
for force in (False, True):
    pol = call(A, "GET", f"/Users/{vid}", token=ta)["Policy"]
    pol["ForceRemoteSourceTranscoding"] = force
    call(A, "POST", f"/Users/{vid}/Policy", pol, token=ta)
    vtok, _ = login(A, "viewer")
    item = call(A, "GET", f"/Items?userId={vid}&recursive=true&includeItemTypes=Movie", token=vtok)["Items"][0]
    pi = call(A, "POST", f"/Items/{item['Id']}/PlaybackInfo?userId={vid}",
              {"DeviceProfile": PROFILE, "MaxStreamingBitrate": 120_000_000, "AutoOpenLiveStream": True}, token=vtok)
    ms = pi["MediaSources"][0]
    print(f"ForceRemoteSourceTranscoding={force}:",
          {k: ms.get(k) for k in ["Protocol", "IsRemote", "SupportsDirectPlay", "SupportsDirectStream", "SupportsTranscoding"]},
          "\n  Path leaks token:", "ApiKey=" in (ms.get("Path") or ""),
          "\n  TranscodingUrl:", (ms.get("TranscodingUrl") or "")[:160])
    if force and ms.get("TranscodingUrl"):
        import urllib.request
        url = A + ms["TranscodingUrl"] + "&ApiKey=" + vtok
        with urllib.request.urlopen(urllib.request.Request(url, headers={"Range": "bytes=0-65535"}), timeout=120) as r:
            print("  TranscodingUrl via A:", r.status, r.headers.get("Content-Type"), len(r.read()), "bytes")
        print("  full TranscodingUrl:", ms["TranscodingUrl"])
