"""Installs the plugin on B from the release repository, the way a user does from the catalog. Exits 1 on any failed check.

argv: spike folder, repository URL as B sees it (.../manifest.json).
"""
import subprocess, sys, time, urllib.parse

sys.path.insert(0, sys.argv[1])
from setup import B, call, login, wait  # spike helpers

REPO = sys.argv[2]
GUID = "6b7f4a52-6d2c-4a8e-9d51-3c1f0e7b2a90"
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

wait(B)
tok, _ = login(B, "admin")
repos = call(B, "GET", "/Repositories", token=tok)
others = [r for r in repos if r["Url"] != REPO]
try:
    call(B, "POST", "/Repositories", others + [{"Name": "Jelly Share", "Url": REPO, "Enabled": True}], token=tok, raw=True)
    pkgs = call(B, "GET", "/Packages", token=tok)
    pkg = next((p for p in pkgs if p["guid"].replace("-", "") == GUID.replace("-", "")), None)
    check(pkg is not None and pkg["versions"][0]["version"] == "0.1.0.0", "catalog lists Jelly Share 0.1.0.0 from the repository")

    q = urllib.parse.urlencode({"assemblyGuid": GUID, "version": "0.1.0.0", "repositoryUrl": REPO})
    call(B, "POST", "/Packages/Installed/" + urllib.parse.quote("Jelly Share") + "?" + q, token=tok, raw=True)
    for _ in range(30):  # the install runs in the background
        if jelly_share(tok):
            break
        time.sleep(1)
    tok = restart_b()
    found = jelly_share(tok)
    check(bool(found) and found[0]["Status"] == "Active" and found[0]["Version"] == "0.1.0.0",
          "after a restart Jelly Share 0.1.0.0 is Active (got %s)" % [(p["Version"], p["Status"]) for p in found])
    pages = call(B, "GET", "/web/ConfigurationPages", token=tok)
    check(any(p["Name"] == "JellyShare" or p.get("PluginId", "").replace("-", "") == GUID.replace("-", "") for p in pages),
          "its configuration page is served")
finally:
    # Leave B as an owner without the plugin, as the other tests expect.
    for p in jelly_share(tok):
        call(B, "DELETE", "/Plugins/%s/%s" % (p["Id"], p["Version"]), token=tok, raw=True)
    call(B, "POST", "/Repositories", others, token=tok, raw=True)
    tok = restart_b()
    check(not jelly_share(tok), "uninstalled again after a restart")

print("ALL PASSED" if not failures else "%d FAILED" % len(failures))
sys.exit(1 if failures else 0)
