"""Playback features through the relay, with C as the owner and A as the viewer. Exits 1 on any failed check.

argv: spike folder.
"""
import json, os, re, subprocess, sys, time, urllib.parse, urllib.request

sys.path.insert(0, sys.argv[1])
from setup import A, C, PROFILE, PW, call, library, login, user, wait  # spike helpers
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from markers import INTRO, seed_intro

DATA = os.path.join(sys.argv[1], "data/a/config/plugins/Jellyfin.Plugin.JellyShare")
failures = []
def check(cond, msg):
    print(("PASS " if cond else "FAIL ") + msg, flush=True)
    if not cond:
        failures.append(msg)

wait(A); wait(C)
ta, _ = login(A, "admin"); tc, _ = login(C, "admin")

# ---- Owner side: C shares two Playback libraries with A's Circle account ---------------------------
pb_movies = library(C, tc, "Playback movies", "movies", "/media/playback/movies")
pb_shows = library(C, tc, "Playback shows", "tvshows", "/media/playback/shows")
circle_c = user(C, tc, "circle-a", [pb_movies, pb_shows])
ctok, _ = login(C, "circle-a")
# Wait for the titles themselves, not for a count. Each library added above cancels the running scan and queues
# another; on Jellyfin unstable (build 2026121421) that queued scan can be lost, leaving the Playback libraries
# empty. So ask for a scan again whenever none is running and a title is still missing.
EXPECTED = {(None, None), (0, 1), (1, 1), (1, 3)}  # the movie, the special, S01E01-E02, S01E03
scan = next(t for t in call(C, "GET", "/ScheduledTasks", token=tc) if t["Key"] == "RefreshLibrary")
for _ in range(150):
    seen = call(C, "GET", f"/Items?userId={circle_c}&recursive=true&includeItemTypes=Movie,Episode&fields=ProviderIds", token=ctok)["Items"]
    if {(i.get("ParentIndexNumber"), i.get("IndexNumber")) for i in seen} >= EXPECTED \
            and all(i.get("ProviderIds", {}).get("Tmdb") or i.get("SeriesId") for i in seen):
        break
    if call(C, "GET", f"/ScheduledTasks/{scan['Id']}", token=tc)["State"] == "Idle":
        call(C, "POST", "/Library/Refresh", token=tc, raw=True)
    time.sleep(2)
else:
    sys.exit(f"C's Circle account never listed the Playback titles: {[(i['Name'], i.get('ParentIndexNumber'), i.get('IndexNumber')) for i in seen]}")

# ---- Owner side: an intro marker on episode 3, before A can ask for it ------------------------------------
e3_c = next(i for i in seen if i.get("ParentIndexNumber") == 1 and i.get("IndexNumber") == 3)
seed_intro(sys.argv[1], "c", e3_c["Id"])
on_c = call(C, "GET", f"/MediaSegments/{e3_c['Id']}", token=ctok)["Items"]
check([(x["Type"], x["StartTicks"], x["EndTicks"]) for x in on_c] == [("Intro", *INTRO)], f"C serves the intro marker of episode 3 to the Circle account ({on_c})")

def tasks_idle():
    time.sleep(1)
    for _ in range(120):
        if all(t["State"] == "Idle" for t in call(A, "GET", "/ScheduledTasks", token=ta)):
            return
        time.sleep(1)

task = next(t for t in call(A, "GET", "/ScheduledTasks", token=ta) if t["Key"] == "JellyShareSync")
def run_sync():
    call(A, "POST", f"/ScheduledTasks/Running/{task['Id']}", token=ta, raw=True)
    tasks_idle()

call(A, "POST", "/JellyShare/Members", {"Name": "carol", "BaseUrl": "http://jelly-c:8096", "UserName": "circle-a", "Password": PW}, token=ta)
try:
    for _ in range(60):
        if (call(A, "POST", "/JellyShare/Members/carol/Check", token=ta).get("Titles") or 0) >= 4:
            break
        time.sleep(2)
    run_sync()
    circle_ids = [f["ItemId"] for f in call(A, "GET", "/Library/VirtualFolders", token=ta) if f["Name"].startswith("Circle ")]
    vid = next(u for u in call(A, "GET", "/Users", token=ta) if u["Name"] == "viewer")["Id"]
    pol = call(A, "GET", f"/Users/{vid}", token=ta)["Policy"]
    pol.update({"EnableAllFolders": False, "EnabledFolders": circle_ids})
    call(A, "POST", f"/Users/{vid}/Policy", pol, token=ta)
    run_sync()
    vtok, _ = login(A, "viewer")

    items = lambda types: [i for i in call(A, "GET", f"/Items?userId={vid}&recursive=true&includeItemTypes={types}&fields=Path,MediaStreams,OfficialRating", token=vtok)["Items"]
                           if "/circle/" in (i.get("Path") or "")]
    def settled(pred, types="Movie,Episode"):
        for _ in range(60):
            found = items(types)
            if pred(found):
                return found
            time.sleep(2)
        return found

    # ---- Episodes: a file holding two episodes, a special, next up --------------------------------------
    eps = settled(lambda f: sum(i["Type"] == "Episode" and "Severance" in i["Path"] for i in f) >= 3, "Episode")
    sev = {(i.get("ParentIndexNumber"), i.get("IndexNumber")): i for i in eps if "Severance" in i["Path"]}
    two = sev.get((1, 1))
    check(two is not None and two["Path"].endswith("S01E01-E02.strm") and two.get("IndexNumberEnd") == 2,
          f"a file holding episodes 1 and 2 is listed as both ({two and (two['Path'].rsplit('/', 1)[-1], two.get('IndexNumberEnd'))})")
    check((0, 1) in sev, f"a special (season 0) is listed ({sorted(k for k in sev if k[0] is not None)})")
    if two:
        call(A, "POST", f"/UserPlayedItems/{two['Id']}?userId={vid}", token=vtok)
        nxt = call(A, "GET", f"/Shows/NextUp?userId={vid}&seriesId={two['SeriesId']}", token=vtok)["Items"]
        check([(i.get("ParentIndexNumber"), i.get("IndexNumber")) for i in nxt] == [(1, 3)], f"after episodes 1-2, next up is episode 3 ({[i['Name'] for i in nxt]})")
        call(A, "DELETE", f"/UserPlayedItems/{two['Id']}?userId={vid}", token=vtok)

    # ---- The owner replaces a file in place: A probes it again ------------------------------------------------
    E3 = "shows/Severance (2022) [tvdbid-371980]/Season 01/Severance S01E03.mkv"
    def make_e3(two_audio):
        inputs = ["-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24", "-f", "lavfi", "-i", "sine=frequency=440"]
        maps = ["-map", "0:v", "-map", "1:a"]
        if two_audio:
            inputs += ["-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo"]
            maps += ["-map", "2:a"]
        tmp = os.path.join(os.path.dirname(E3), "tmp.mkv")
        subprocess.run(["podman", "run", "--rm", "-v", os.path.join(sys.argv[1], "media/c/playback") + ":/out:Z", "--entrypoint", "/usr/lib/jellyfin-ffmpeg/ffmpeg",
                        os.environ["JELLYSHARE_MEDIA_IMAGE"], "-hide_banner", "-loglevel", "error", "-y"]
                       + inputs + ["-t", "5"] + maps + ["-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "/out/" + tmp], check=True)
        os.replace(os.path.join(sys.argv[1], "media/c/playback", tmp), os.path.join(sys.argv[1], "media/c/playback", E3))
        call(C, "POST", "/Library/Refresh", token=tc)
        for _ in range(60):  # C notices the new file
            e3 = [i for i in call(C, "GET", f"/Items?userId={circle_c}&recursive=true&includeItemTypes=Episode&fields=MediaStreams", token=ctok)["Items"] if i.get("IndexNumber") == 3]
            if e3 and sum(st["Type"] == "Audio" for st in e3[0].get("MediaStreams", [])) == (2 if two_audio else 1):
                return
            time.sleep(2)
    def audio_on_a():
        e3 = [i for i in items("Episode") if i.get("IndexNumber") == 3 and i.get("ParentIndexNumber") == 1]
        return sum(st["Type"] == "Audio" for st in e3[0].get("MediaStreams", [])) if e3 else None
    try:
        make_e3(True)
        run_sync()
        for _ in range(30):
            if audio_on_a() == 2:
                break
            time.sleep(2)
        check(audio_on_a() == 2, f"an episode the owner replaces with a two-audio file shows both tracks after a Sync ({audio_on_a()} audio)")
    finally:
        make_e3(False)
        run_sync()

    # ---- Intro marker relayed from the owner ---------------------------------------------------------------
    seg_task = next(t for t in call(A, "GET", "/ScheduledTasks", token=ta) if t["Key"] == "TaskExtractMediaSegments")
    call(A, "POST", f"/ScheduledTasks/Running/{seg_task['Id']}", token=ta, raw=True)
    tasks_idle()
    e3_a = next(i for i in items("Episode") if i.get("ParentIndexNumber") == 1 and i.get("IndexNumber") == 3)
    on_a = call(A, "GET", f"/MediaSegments/{e3_a['Id']}", token=vtok)["Items"]
    check([(x["Type"], x["StartTicks"], x["EndTicks"]) for x in on_a] == [("Intro", *INTRO)],
          f"the owner's intro marker reaches the viewer, so clients offer Skip intro ({on_a})")

    # ---- Audio tracks and subtitles of a Remote movie -----------------------------------------------------
    # A TV-like profile that plays nothing directly, so A itself picks the tracks (a browser given the raw file picks them itself).
    TV = dict(PROFILE, DirectPlayProfiles=[], SubtitleProfiles=[{"Format": "vtt", "Method": "External"}])
    def tears():
        return next(i for i in items("Movie") if "Tears of Steel" in i["Name"])
    def play_url(audio=None, sub=None):
        t = tears()
        q = (f"&audioStreamIndex={audio}" if audio is not None else "") + (f"&subtitleStreamIndex={sub}" if sub is not None else "")
        pi = call(A, "POST", f"/Items/{t['Id']}/PlaybackInfo?userId={vid}&mediaSourceId={t['Id']}{q}",
                  {"DeviceProfile": TV, "MaxStreamingBitrate": 120_000_000, "AutoOpenLiveStream": True}, token=vtok)
        u = pi["MediaSources"][0]["TranscodingUrl"]
        return "http://localhost:8096" + u + ("" if "ApiKey=" in u else "&ApiKey=" + vtok), pi["MediaSources"][0]
    def in_a(cmd):
        return subprocess.run(["podman", "exec", "jelly-a", "sh", "-c", cmd], capture_output=True, text=True, timeout=240)
    def mean_volume(url):
        out = in_a(f"/usr/lib/jellyfin-ffmpeg/ffmpeg -hide_banner -nostats -i '{url}' -t 4 -vn -af volumedetect -f null - 2>&1").stdout
        m = re.search(r"mean_volume: (-?[\d.]+) dB", out)
        return float(m.group(1)) if m else None
    def bar_brightness(url, at_s):
        """Brightness of the area where the PGS cue draws a white bar, at a time: seeking in A's playlist as a client does."""
        r = in_a(f"/usr/lib/jellyfin-ffmpeg/ffmpeg -v error -ss {at_s} -i '{url}' -frames:v 1 -vf crop=200:20:220:310,scale=1:1,format=gray -f rawvideo - | od -An -tu1")
        out = r.stdout.split()
        if not out:
            print("DEBUG", url[:300], r.stderr[-300:])
        return int(out[0]) if out else None

    streams = [(s["Type"], s.get("Codec", "").lower(), s.get("Language")) for s in tears().get("MediaStreams", [])]
    check(("Audio", "aac", "fra") in streams and ("Subtitle", "pgssub", "eng") in streams and ("Subtitle", "subrip", "fra") in streams,
          f"under the cap, A sees both audio tracks, the PGS and the embedded text subtitles ({streams})")
    eng, fra = mean_volume(play_url(audio=1)[0]), mean_volume(play_url(audio=2)[0])
    check(eng is not None and fra is not None and eng > -40 > fra, f"the second audio track can be chosen (English {eng} dB, French {fra} dB)")
    pgs = next(s["Index"] for s in tears()["MediaStreams"] if s.get("Codec", "").lower() == "pgssub")
    srt = next(s["Index"] for s in tears()["MediaStreams"] if s.get("Codec", "").lower() == "subrip")
    on, off = bar_brightness(play_url(sub=pgs)[0], 2), bar_brightness(play_url(sub=-1)[0], 2)  # -1: subtitles off (the PGS track is the default one)
    check(on is not None and off is not None and on > 230 > off, f"PGS subtitles are burnt in by A ({on} with, {off} without)")
    _, ms = play_url(sub=srt)
    vtt_url = next((s.get("DeliveryUrl") for s in ms["MediaStreams"] if s["Index"] == srt), None)
    vtt = in_a(f"curl -s -m 120 'http://localhost:8096{vtt_url}'").stdout if vtt_url else ""
    check("Sous-titre" in vtt, f"embedded text subtitles are served to the client as WebVTT ({vtt_url and vtt_url.split('?')[0]}: {vtt[:40]!r})")
    # Resuming = seeking in the playlist: the second PGS cue is shown from 6 s to 9 s, none from 4 s to 6 s.
    url = play_url(sub=pgs)[0]
    at7, at5 = bar_brightness(url, 7), bar_brightness(url, 5)
    check(at7 is not None and at5 is not None and at7 > 230 > at5, f"resuming at 7 s shows the picture of 7 s ({at7} at 7 s, {at5} at 5 s)")

    # ---- Over the owner's cap: the owner's single-audio HLS transcode ---------------------------------------
    cu = call(C, "GET", f"/Users/{circle_c}", token=tc)["Policy"]
    cu["RemoteClientBitrateLimit"] = 200_000
    call(C, "POST", f"/Users/{circle_c}/Policy", cu, token=tc)
    try:
        run_sync()
        for _ in range(40):
            if play_url()[1].get("Container") == "hls":
                break
            time.sleep(2)
        over = [(s["Type"], s.get("Codec", "").lower(), s.get("Language")) for s in tears().get("MediaStreams", [])]
        vol = mean_volume(play_url()[0])
        check(vol is not None and vol > -40, f"over the cap, the title plays with the owner's default audio track ({vol} dB)")
        print(f"INFO over the cap, A sees only: {over}")
    finally:
        cu["RemoteClientBitrateLimit"] = 0
        call(C, "POST", f"/Users/{circle_c}/Policy", cu, token=tc)
        run_sync()

    # ---- Parental rating on the Circle libraries -------------------------------------------------------------
    ratings = {r["Name"]: r["Value"] for r in call(A, "GET", "/Localization/ParentalRatings", token=ta) if "Value" in r}
    pol = call(A, "GET", f"/Users/{vid}", token=ta)["Policy"]
    try:
        pol.update({"MaxParentalRating": ratings.get("TV-PG", ratings.get("PG")), "BlockUnratedItems": []})
        call(A, "POST", f"/Users/{vid}/Policy", pol, token=ta)
        names = {i["Name"]: i.get("OfficialRating") for i in items("Movie,Episode")}
        rated_ma = [n for n, r in names.items() if r in ("TV-MA", "R")]
        check(not rated_ma and "Big Buck Bunny" in names, f"a parental limit hides the Remote titles above it ({names})")
        pol["BlockUnratedItems"] = ["Movie"]
        call(A, "POST", f"/Users/{vid}/Policy", pol, token=ta)
        names = {i["Name"]: i.get("OfficialRating") for i in items("Movie")}
        check(all(r for r in names.values()), f"blocking unrated movies hides the Remote ones without a rating ({names})")
    finally:
        pol.update({"MaxParentalRating": None, "BlockUnratedItems": []})
        call(A, "POST", f"/Users/{vid}/Policy", pol, token=ta)
finally:
    # Leave A as the Sync suite expects it: carol is added there by that suite itself.
    call(A, "DELETE", "/JellyShare/Members/carol", token=ta, raw=True)
    run_sync()

print(f"\n{'ALL PASSED' if not failures else str(len(failures)) + ' FAILED'}")
sys.exit(1 if failures else 0)
