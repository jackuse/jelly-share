# Installing Jelly Share

How to join a **Circle**: see the other **Members'** titles on your own Jellyfin, and let them see yours. Terms are defined in [GLOSSARY.md](../GLOSSARY.md).

Each Member has two sides:

- **Owner side**: you let a friend read your server. This is plain Jellyfin plus Tailscale; no plugin is needed.
- **Viewer side**: your server lists and plays your friends' titles. This needs the Jelly Share plugin.

Most Circles do both, since sharing is meant to be reciprocal.

## Requirements

- Jellyfin **12.4** or later on every Home server.
- **Tailscale** on every Home server (not on TVs or phones). Each Member shares their server with the others using Tailscale node sharing. See [Tailscale setup](#tailscale-setup).

## Tailscale setup

The goal: each Member reaches the other Members' Jellyfin on port 8096, and nothing else of their homelab.

**Never invite a friend as a user of your tailnet.** Tailscale's default policy allows everyone to reach everything (`"*" → "*:*"`), so an invited user would see your whole homelab.

### Option A: one tailnet each, share the Jellyfin node (recommended)

Each Member has their own Tailscale account (the free plan is enough) and shares only their Jellyfin node with the others.

What node sharing gives you on its own ([Tailscale: sharing](https://tailscale.com/kb/1084/sharing)):

- The friend sees the shared node only, not the rest of your tailnet.
- A shared node is quarantined in the recipient's tailnet: it receives connections but cannot start any. Your server cannot reach anything on their side, and the other way round.
- A shared node does not advertise its subnet routes: a LAN behind your subnet router stays out of reach. Do not tick **Allow use as an exit node** on the Jellyfin node: a shared exit node is exposed to the other tailnet.

That is why sharing is **reciprocal**: A shares their server with B, B shares theirs with A, and each viewer's server opens the connection to the owner's server.

**1. Give Jellyfin a node of its own, logged in as you.** Sharing shares a whole node, every port included. If Tailscale runs on the Docker or Proxmox host that also runs your other services, the friend can reach all their ports. Run Tailscale in a sidecar container that only Jellyfin uses (a dedicated LXC or VM works too).

This node must **not be tagged**. Only users accept shares, and tagged machines cannot reach a node shared from another tailnet; the same node is both your shared server and the one that reaches your friends' servers. Make an auth key **without tags** (the node then belongs to you), and once the node is up, turn off **key expiry** for it in **Admin console → Machines**, or it logs out after a few months.

```yaml
services:
  ts-jellyfin:
    image: tailscale/tailscale
    hostname: jellyfin-alice
    environment:
      - TS_AUTHKEY=tskey-auth-...   # a key made by you, without tags
      - TS_STATE_DIR=/var/lib/tailscale
      - TS_USERSPACE=false          # kernel networking, so Jellyfin gets the Tailscale interface
    volumes: [./ts-state:/var/lib/tailscale]
    devices: [/dev/net/tun]
    cap_add: [net_admin, net_raw]
    restart: unless-stopped
  jellyfin:
    image: jellyfin/jellyfin
    network_mode: service:ts-jellyfin   # Jellyfin uses the sidecar's network
    # ... your usual volumes
```

**2. Allow port 8096 only.** Connections to a shared node follow the policy of the tailnet that owns it, and the default policy lets everything through, shared users included. Users who accepted one of your shares are `autogroup:shared`. In **Admin console → Access controls**, replace the allow-all rule with the following, using your Jellyfin node's `100.x.y.z` address:

```jsonc
{
  "hosts": { "jellyfin": "100.x.y.z" },
  "grants": [
    // You, on all your devices
    { "src": ["autogroup:member"], "dst": ["*"], "ip": ["*"] },
    // Circle Members: your Jellyfin only, port 8096 only
    { "src": ["autogroup:shared"], "dst": ["jellyfin"], "ip": ["tcp:8096"] }
  ]
}
```

Every Member puts the same policy in their own tailnet: that is what protects their homelab from you.

**3. Share.** In **Admin console → Machines**, open the menu of your Jellyfin node, choose **Share**, then **Share by email** or **Copy invite link** (an invite expires after 30 days). Each friend accepts it while logged in to the account that owns their Jellyfin node. They do the same for you. A shared node is reached by its full name, for example `http://jellyfin-paul.<their-tailnet>.ts.net:8096`; the short name `jellyfin-paul` does not work. Its `100.x.y.z` address works too.

To remove a Member, revoke their share in **Admin console → Machines**.

### Option B: one tailnet for the whole Circle

If you prefer to keep everything on one account:

- Do not invite the friends as users. Add `"tagOwners": { "tag:jellyfin": ["autogroup:admin"] }` to your policy, then give each friend an auth key tagged `tag:jellyfin` for their Jellyfin sidecar (same compose file as above). Their node joins your tailnet as a tagged machine, with no key expiry, and they get no access to your console.
- Policy: keep your `autogroup:member` grant, and add `{ "src": ["tag:jellyfin"], "dst": ["tag:jellyfin"], "ip": ["tcp:8096"] }`.

The drawbacks: you administer their nodes, and as the admin you could change the policy and reach them, so they must trust you. A `tailscaled` belongs to one tailnet only, so a friend whose homelab already uses their own tailnet needs the sidecar anyway. To remove a Member, delete their node in **Admin console → Machines**; revoking the auth key alone does not disconnect a node that already joined.

### Check the isolation

From a friend's server, before sending the Circle accounts:

```bash
curl http://jellyfin-alice.<your-tailnet>.ts.net:8096/System/Info/Public   # answers
nc -zv -w3 jellyfin-alice.<your-tailnet>.ts.net 22                          # fails
tailscale ping <100.x address of another of your machines>                 # finds nothing
```

## 1. Install the plugin (viewer side)

### From the plugin repository

1. In **Dashboard → Plugins → Repositories**, press **+** and add the Jelly Share repository: `https://github.com/jackuse/jelly-share/releases/latest/download/manifest.json` (see [README](../README.md#release)).
2. In **Dashboard → Plugins → Catalog**, open **Jelly Share** and press **Install**.
3. Restart Jellyfin.
4. In **Dashboard → Plugins**, Jelly Share is listed as **Active**.

Updates then show up in the catalog like any other plugin.

### By hand

1. Get the two files `Jellyfin.Plugin.JellyShare.dll` and `JellyShare.Core.dll`, from the release zip or by building them (see [README](../README.md#build)).
2. Copy them into a folder named `JellyShare_0.2.0.0` inside Jellyfin's `plugins` folder:

   | Install | `plugins` folder |
   |---------|------------------|
   | Docker | `/config/plugins` (the volume mounted as `/config`) |
   | Debian/Ubuntu package | `/var/lib/jellyfin/plugins` |
   | Windows | `%ProgramData%\Jellyfin\Server\plugins` |

3. Restart Jellyfin.
4. In **Dashboard → Plugins**, Jelly Share is listed as **Active**.

![Plugins page with Jelly Share 0.1.0.0 Active](images/plugins.png)

## 2. Give each friend a Circle account (owner side)

If Jelly Share is installed on your server, its **Add a Member** wizard makes this account for you (step 1 of section 3) and shows the password to send. The rest of this section is for a server without the plugin, or to change the account later.

For every other Member, create a restricted user on your server in **Dashboard → Users → +**:

- **Name**: for example `circle-paul`. Not an administrator.
- **Library access**: every library you share. Leave out the ones you want to keep private (your **Excluded libraries**).
- **Internet streaming bitrate limit**: this is the **Circle bitrate cap**. Above it, your server transcodes before sending; below it, the raw file is sent.
- **Maximum active sessions**: this does not limit how many titles the friend plays at once. Their server uses one session for all its streams. The bitrate cap is what limits your upload.
- Turn off deleting, downloading and anything else this friend does not need.

Then share your server with that friend on Tailscale (node sharing, see [Tailscale setup](#tailscale-setup)). Send them its Tailscale address, for example `http://yourserver.tailnet.ts.net:8096`, and the Circle account's user name and password.

Never give a friend an admin account or an API key.

> **One Circle account per friend, on every server.** If you share with Paul and Marie, your server has `circle-paul` and `circle-marie`, and theirs each have their own account for you. Never give the same account to two friends, and never enter the same account twice in the plugin:
>
> - the bitrate cap applies per account, so two friends on one account share it;
> - to remove one friend you disable their account; with a shared account you would cut off both;
> - when one Jellyfin logs in twice with the same account, the second login revokes the first token, so the first Member turns red (**Revoked**) on the next Sync.

## 3. Add your friends as Members (viewer side)

Open **Dashboard → Plugins → Jelly Share**. Like **Dashboard → Users**, the page shows one card per Member, with a status dot: green when online, orange when offline (their titles stay listed), red when access was revoked.

The page is in English or French, following the display language chosen in Jellyfin (any other language gets English).

![Jelly Share page: a connected Member, a friend not connected yet, Sync now, and the playback address setting](images/page-list.png)

Joining takes one half on each side: you **share** with your friend, and you **connect** to them. The halves can be done in any order, days apart, and neither of you needs the other to be there. For example:

1. You share with Paul, and send him the account. His card on your page reads **Not connected yet**.
2. Later, Paul connects to your server with that account and shares his own with you.
3. Later still, you open Paul's card and press **Connect to their server**.

Press **+** and choose **Share with a friend** (step 1 below) or **Connect to a friend** (steps 2 to 4). Use the same name for your friend in both: it links their card to their `circle-<name>` account.

1. **Their account on your server.** Enter your friend's name, tick the libraries to share, and set the Circle bitrate cap. The plugin makes the restricted `circle-<name>` account described in section 2 (never with access to your Circle libraries) and shows its password once: send it to your friend with your server's Tailscale address. Then go on to connect, or press **Finish** and do it later from their card. An account you made yourself counts too, if it is named `circle-<name>`.
2. **Tailscale.** Share your server with your friend on Tailscale and accept their share, then tick **Done**.
3. **Their server.** Enter your friend's name and their Tailscale address, with the port. **Check the address** tells you whether a Jellyfin answers there, with its name and version, or why not.
4. **Your account on their server.** Enter the Circle account they made for you. The plugin logs in, keeps a token (not the password), and reads their titles right away. **Sync now and finish** brings their titles into your Circle libraries.

![Wizard, step 1 done: the Circle account made for Paul, to send him](images/page-add-account.png)

![Wizard, step 4: logged in to the friend's server and their titles read](images/page-add-done.png)

If the password was lost, open the waiting friend's card and press **New password**. A Member you have no account for reads **Not shared back**: open their card and press **Share with them**. A disabled account counts as not shared.

Click a card to see the Member's details: status and reason, titles shared, bitrate cap, when it was last reachable. **Check now** asks their server right away. **Change the address** takes their new address if their server moved (a new Tailscale name), without the password. **Log in again** takes a new password if they re-enabled or recreated your Circle account. **Remove from the Circle** removes them.

![Detail of a Member: online, and one of their titles not shared because it has no id](images/page-detail.png)

## 4. Run a Sync

The Sync reads every Member's catalog and updates your Circle libraries. It runs every 6 hours. To run it now, press **Sync now** on the Jelly Share page. It is also listed under **Dashboard → Scheduled Tasks → Jelly Share → Sync Circle**.

![Scheduled tasks: Sync Circle under Jelly Share](images/tasks.png)

The first Sync:

- creates the **Circle movies** and **Circle shows** libraries;
- writes a small `.strm` file for each Remote title, plus its external text subtitles;
- starts a library scan, after the running one if a scan is already in progress;
- turns on *Force remote source transcoding* for every local user who can see a Circle library, so that playback always goes through your server.

## 5. What it looks like

The Circle libraries appear next to your own on the home screen. Who can see them is set with Jellyfin's normal per-user **Library access**.

![Home screen: Circle movies, Circle shows and My movies](images/home.png)

Remote titles get their artwork and metadata from your own Jellyfin, as usual. A title you already own is not listed again.

![Circle movies library with two Remote titles](images/circle-movies.png)

A Remote title plays like any other. The detail page shows its runtime, its codecs and the external subtitles copied from the owner.

![Detail page of a Remote title: runtime, codecs, external subtitles, play button](images/movie-details.png)

If the owner's server is offline, the title stays listed. Playback then uses another Member's Copy, or shows an error.

If a friend's server suddenly shares less than half the titles it shared before (a library being rebuilt, access unticked by mistake), the plugin keeps the previous list for one Sync and says why on the Member's card. The drop is applied at the next Sync if it is still there. When titles come back, they keep their watched state and favourites. The same goes when a friend renames a title or a series; if they re-identify it as another film (another TMDB id), it starts unwatched.

When a friend has several versions of a title (4K and 1080p), the plugin plays the first one their server can send without transcoding under the bitrate cap they set for you. To play another one, or another friend's copy, pick it in the title's version list.

## Removing a Member

1. Viewer side: open the Member's card and press **Remove from the Circle**. Their titles disappear at the next Sync.
2. Owner side: disable the Circle account you made for them, and revoke the Tailscale share.

## Playback address

Each Remote title is a `.strm` file holding an address of the plugin on your own server, which only your server fetches. The address carries a secret generated at install, so a reverse proxy or `tailscale serve` on the same machine does not open it to other people. By default it follows Jellyfin's own HTTP port and base URL (**Dashboard → Networking**), for example `http://localhost:8096`. Leave it empty unless that cannot work in your setup. It is **not** your server's public address: through a reverse proxy (Traefik, Nginx…) every play would be refused with `403 Forbidden`, so the page tries the address before saving it. To set one, use **Playback address** on the Jelly Share page; the `.strm` files are rewritten at the next Sync.

## Current limits

- After the owner changes the bitrate cap, a play can fail until the next Sync.
- Only external text subtitles (SRT, ASS/SSA, WebVTT) are copied, and only those of the first Copy.
- Over the owner's bitrate cap, a Remote title has one audio track (the owner's default) and no embedded subtitles. Under the cap, every track is there.
- No trickplay thumbnails or chapter images on Remote titles. Intro and credits markers do come from the owner, if their server has them (for example with the Intro Skipper plugin): *Skip intro* then shows on your side too.
- Parental ratings work as for your own titles. A Remote title with no rating is shown to everyone unless the user's *Block items with no rating* option is set.
- Only movies and shows are shared. Music, books, live TV, extras (trailers, behind the scenes, theme songs) and the owner's collections are not.
- A title must have a TMDB, IMDB or TVDB id (for an episode, on its series) on its owner's server to be shared. Titles without one are left out; the Member's card on the Jelly Share page counts them and names a few, so their owner can identify them.
- Watch progress stays with the Remote title on your server. If you later add your own copy of the title, it starts unwatched.
- By default, the first entry of a title's version list plays: the plugin tries the friends' copies in alphabetical order of their names and plays the first that answers, and on that server the first file it can send under the bitrate cap. When a title has several files in the Circle, the other entries (for example *paul 4K*, *lea Full HD*) play that friend's file only: if that friend is offline, the play fails instead of switching. External subtitle files and intro and credits markers are those of the first entry; the other entries have only the subtitles inside their file.
- A friend can't limit how many of their titles you play at once: only the bitrate cap protects their upload.
- Tested on the web client and on Android TV. iOS, Kodi, Chromecast and DLNA are not checked yet.
- The Jellyfin app for Android phones (seen with 2.7.3) can close when it starts a Remote title. Tick **Make Circle titles play in the Android phone app** in the settings of the Jelly Share page. Your server then sends that app, and only that one, Remote titles as an HLS stream; it copies the video when the phone can read it, without re-encoding it. Choosing **Video player type → Web player** in the app's own settings may also help.
- **Download** on a Remote title gives the small `.strm` file, not the video.
