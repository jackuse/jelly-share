"""Installs the plugin on B from the release repository, the way a user does from the catalog, then lets Jellyfin
update it to the next version and checks nothing the user set up is lost. Exits 1 on any failed check.

argv: spike folder, repository URL as B sees it (.../manifest.json). The repository lists 0.1.0.0 and 0.2.0.0.
"""
import json, os, shutil, subprocess, sys, time, urllib.parse

sys.path.insert(0, sys.argv[1])
from setup import B, call, login, wait, PW  # spike helpers

REPO = sys.argv[2]
MANIFEST = os.path.join(os.environ["RELEASE_DIR"], "manifest.json")  # the file behind REPO
GUID = "6b7f4a52-6d2c-4a8e-9d51-3c1f0e7b2a90"
B_PLUGINS = os.path.join(sys.argv[1], "data/b/config/plugins")
CONFIG_XML = os.path.join(B_PLUGINS, "configurations/Jellyfin.Plugin.JellyShare.xml")
failures = []
def check(cond, msg):
    print(("PASS " if cond else "FAIL ") + msg)
    if not cond:
        failures.append(msg)

def restart_b():
    subprocess.run(["podman", "restart", "jelly-b"], check=True, capture_output=True)
    time.sleep(3)
    wait(B)
    return login(B, "admin")[0]

def jelly_share(tok):
    return [p for p in call(B, "GET", "/Plugins", token=tok) if p["Id"].replace("-", "") == GUID.replace("-", "")]

def versions(tok):
    return [(p["Version"], p["Status"]) for p in jelly_share(tok)]

def run_task(tok, key):
    task = next(t for t in call(B, "GET", "/ScheduledTasks", token=tok) if t["Key"] == key)
    call(B, "POST", "/ScheduledTasks/Running/" + task["Id"], token=tok, raw=True)
    time.sleep(2)
    for _ in range(120):
        if call(B, "GET", "/ScheduledTasks/" + task["Id"], token=tok)["State"] == "Idle":
            return
        time.sleep(1)

wait(B)
tok, _ = login(B, "admin")
repos = call(B, "GET", "/Repositories", token=tok)
others = [r for r in repos if r["Url"] != REPO]
try:
    call(B, "POST", "/Repositories", others + [{"Name": "Jelly Share", "Url": REPO, "Enabled": True}], token=tok, raw=True)
    pkgs = call(B, "GET", "/Packages", token=tok)
    pkg = next((p for p in pkgs if p["guid"].replace("-", "") == GUID.replace("-", "")), None)
    listed = [v["version"] for v in pkg["versions"]] if pkg else []
    check(listed == ["0.2.0.0", "0.1.0.0"], f"catalog lists Jelly Share 0.2.0.0 and 0.1.0.0 from the repository ({listed})")

    # Jellyfin runs Update Plugins by itself at every start: hide 0.2.0.0 until the update is what is being tested.
    both = open(MANIFEST).read()
    old = json.loads(both)
    old[0]["versions"] = [v for v in old[0]["versions"] if v["version"] == "0.1.0.0"]
    with open(MANIFEST, "w") as f:
        json.dump(old, f)

    q = urllib.parse.urlencode({"assemblyGuid": GUID, "version": "0.1.0.0", "repositoryUrl": REPO})
    call(B, "POST", "/Packages/Installed/" + urllib.parse.quote("Jelly Share") + "?" + q, token=tok, raw=True)
    for _ in range(30):  # the install runs in the background
        if jelly_share(tok):
            break
        time.sleep(1)
    tok = restart_b()
    check(versions(tok) == [("0.1.0.0", "Active")], f"after a restart Jelly Share 0.1.0.0 is Active ({versions(tok)})")
    pages = call(B, "GET", "/web/ConfigurationPages", token=tok)
    check(any(p["Name"] == "JellyShare" or p.get("PluginId", "").replace("-", "") == GUID.replace("-", "") for p in pages),
          "its configuration page is served")

    # What a user sets up on 0.1.0.0: a Member (A, through its viewer account) and a playback address.
    status, _, _ = call(B, "POST", "/JellyShare/Members", {"Name": "alice", "BaseUrl": "http://jelly-a:8096", "UserName": "viewer", "Password": PW}, token=tok, raw=True)
    call(B, "POST", "/JellyShare/Settings", {"PlaybackBaseUrl": "http://127.0.0.1:8096/"}, token=tok)
    before_xml = open(CONFIG_XML).read()
    check(status == 200 and "<Token>" in before_xml and "<PlaySecret>" in before_xml, "0.1.0.0 keeps a Member and the settings")

    # Jellyfin's own "Update Plugins" task, as it runs every day on a user's server.
    with open(MANIFEST, "w") as f:
        f.write(both)
    run_task(tok, "PluginUpdates")
    tok = restart_b()
    check(versions(tok) == [("0.2.0.0", "Active")], f"the Update Plugins task moves it to 0.2.0.0, the only one Active ({versions(tok)})")
    after_xml = open(CONFIG_XML).read()
    members = call(B, "GET", "/JellyShare/Members", token=tok)
    settings = call(B, "GET", "/JellyShare/Settings", token=tok)
    check(after_xml == before_xml and [m["Name"] for m in members] == ["alice"] and settings["PlaybackBaseUrl"] == "http://127.0.0.1:8096/",
          f"the update keeps the Member, its token, the play secret and the settings ({[m['Name'] for m in members]}, {settings['PlaybackBaseUrl']})")
finally:
    # Leave B as an owner without the plugin, as the other tests expect.
    for p in jelly_share(tok):
        call(B, "DELETE", "/Plugins/%s/%s" % (p["Id"], p["Version"]), token=tok, raw=True)
    call(B, "POST", "/Repositories", others, token=tok, raw=True)
    tok = restart_b()
    check(not jelly_share(tok), "uninstalled again after a restart")
    # Jellyfin keeps a removed plugin's configuration: drop it so the next run starts from a clean install.
    if os.path.exists(CONFIG_XML):
        os.remove(CONFIG_XML)
    shutil.rmtree(os.path.join(B_PLUGINS, "Jellyfin.Plugin.JellyShare"), ignore_errors=True)

print("ALL PASSED" if not failures else "%d FAILED" % len(failures))
sys.exit(1 if failures else 0)
