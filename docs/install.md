# Installing Jelly Share

How to join a **Circle**: see the other **Members'** titles on your own Jellyfin, and let them see yours. Terms are defined in [GLOSSARY.md](../GLOSSARY.md).

Each Member has two sides:

- **Owner side**: you let a friend read your server. This is plain Jellyfin plus Tailscale; no plugin is needed.
- **Viewer side**: your server lists and plays your friends' titles. This needs the Jelly Share plugin.

Most Circles do both, since sharing is meant to be reciprocal.

## Requirements

- Jellyfin **12.4** or later on every Home server.
- **Tailscale** on every Home server (not on TVs or phones). Each Member shares their server with the others using Tailscale node sharing.

## 1. Install the plugin (viewer side)

### From the plugin repository

1. In **Dashboard → Plugins → Repositories**, press **+** and add the Jelly Share repository: the `manifest.json` address the Circle got from whoever publishes the release (see [README](../README.md#release)).
2. In **Dashboard → Plugins → Catalog**, open **Jelly Share** and press **Install**.
3. Restart Jellyfin.
4. In **Dashboard → Plugins**, Jelly Share is listed as **Active**.

Updates then show up in the catalog like any other plugin.

### By hand

1. Get the two files `Jellyfin.Plugin.JellyShare.dll` and `JellyShare.Core.dll`, from the release zip or by building them (see [README](../README.md#build)).
2. Copy them into a folder named `JellyShare_0.1.0.0` inside Jellyfin's `plugins` folder:

   | Install | `plugins` folder |
   |---------|------------------|
   | Docker | `/config/plugins` (the volume mounted as `/config`) |
   | Debian/Ubuntu package | `/var/lib/jellyfin/plugins` |
   | Windows | `%ProgramData%\Jellyfin\Server\plugins` |

3. Restart Jellyfin.
4. In **Dashboard → Plugins**, Jelly Share is listed as **Active**.

![Plugins page with Jelly Share 0.1.0.0 Active](images/plugins.png)

## 2. Give each friend a Circle account (owner side)

For every other Member, create a restricted user on your server in **Dashboard → Users → +**:

- **Name**: for example `circle-paul`. Not an administrator.
- **Library access**: every library you share. Leave out the ones you want to keep private (your **Excluded libraries**).
- **Internet streaming bitrate limit**: this is the **Circle bitrate cap**. Above it, your server transcodes before sending; below it, the raw file is sent.
- **Maximum active sessions**: this does not limit how many titles the friend plays at once. Their server uses one session for all its streams. The bitrate cap is what limits your upload.
- Turn off deleting, downloading and anything else this friend does not need.

Then share your server with that friend on Tailscale (node sharing). Send them its Tailscale address, for example `http://yourserver.tailnet.ts.net:8096`, and the Circle account's user name and password.

Never give a friend an admin account or an API key.

> **One Circle account per friend, on every server.** If you share with Paul and Marie, your server has `circle-paul` and `circle-marie`, and theirs each have their own account for you. Never give the same account to two friends, and never enter the same account twice in the plugin:
>
> - the bitrate cap applies per account, so two friends on one account share it;
> - to remove one friend you disable their account; with a shared account you would cut off both;
> - when one Jellyfin logs in twice with the same account, the second login revokes the first token, so the first Member turns red (**Revoked**) on the next Sync.

## 3. Add your friends as Members (viewer side)

Open **Dashboard → Plugins → Jelly Share**. Like **Dashboard → Users**, the page shows one card per Member, with a status dot: green when online, orange when offline (their titles stay listed), red when access was revoked.

![Jelly Share page: one card per Member, Sync now, and the playback address setting](images/page-list.png)

Press **+** and enter, for each friend:

- a **Member name** (any label);
- their **Home server address** (their Tailscale address, with the port);
- the **Circle account** user name and password they created for you.

The plugin exchanges the password for a token and does not store the password.

![Add a Member form](images/page-add.png)

Click a card to see the Member's details: status and reason, titles shared, bitrate cap, when it was last reachable. **Check now** asks their server right away. **Change the address** takes their new address if their server moved (a new Tailscale name), without the password. **Log in again** takes a new password if they re-enabled or recreated your Circle account. **Remove from the Circle** removes them.

![Detail of an offline Member, after Check now](images/page-detail.png)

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

When a friend has several versions of a title (4K and 1080p), the plugin plays the first one their server can send without transcoding under the bitrate cap they set for you.

## Removing a Member

1. Viewer side: open the Member's card and press **Remove from the Circle**. Their titles disappear at the next Sync.
2. Owner side: disable the Circle account you made for them, and revoke the Tailscale share.

## Playback address

Each Remote title is a `.strm` file holding an address of the plugin on your own server, which only your server fetches. The address carries a secret generated at install, so a reverse proxy or `tailscale serve` on the same machine does not open it to other people. By default it follows Jellyfin's own HTTP port and base URL (**Dashboard → Networking**), for example `http://localhost:8096`. If that cannot work in your setup, set **Playback address** on the Jelly Share page; the `.strm` files are rewritten at the next Sync.

## Current limits

- After the owner changes the bitrate cap, a play can fail until the next Sync.
- Only external text subtitles (SRT, ASS/SSA, WebVTT) are copied, and only those of the first Copy.
- Over the owner's bitrate cap, a Remote title has one audio track (the owner's default) and no embedded subtitles. Under the cap, every track is there.
- No trickplay thumbnails or chapter images on Remote titles. Intro and credits markers do come from the owner, if their server has them (for example with the Intro Skipper plugin): *Skip intro* then shows on your side too.
- Parental ratings work as for your own titles. A Remote title with no rating is shown to everyone unless the user's *Block items with no rating* option is set.
- Tested on the web client. Android TV and mobile clients are not checked yet.
