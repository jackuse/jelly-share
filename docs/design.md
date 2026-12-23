# Jelly Share — design decisions

Outcome of the 2026-12-16 grilling session. Vocabulary: [GLOSSARY.md](../GLOSSARY.md). Research: [docs/research/](research/). Options considered: [solutions.md](solutions.md).

## Scope

- A **Circle** of about 4 **Members**, each with a **Home server** on Jellyfin **12.x only** (.NET 10). This is a personal tool, not a product.
- Members can **browse and play** each other's titles. No media file is ever copied; only external subtitle files are.
- Sharing is **reciprocal**. Every library is shared with the whole Circle except **Excluded libraries**.
- No social features: no activity feed and no "who watched what".

## Architecture

- We build our own Jellyfin plugin, inspired by MSFP ([ADR 0001](adr/0001-build-own-plugin-inspired-by-msfp.md)).
- **Remote titles** live in separate **Circle libraries** ("Circle movies", "Circle shows"). This is so local Jellyfin users can be given or denied access with native permissions.
- Each Remote title is a `.strm` file whose URL points to the plugin's playback endpoint on the viewer's own Home server ([ADR 0004](adr/0004-strm-files-pointing-to-local-plugin.md)).
- Titles are deduplicated by TMDB/TVDB id, and **episodes** by season and episode number. Your own **Copy** hides any Remote title for the same thing. Among Remote Copies, the best available one is picked at play time, with fallback if a server is offline or busy.
- Remote titles stay listed when their owner's server is offline. Playback then falls back to another Copy or shows a clear error.

## Access and network

- Each Member gives every other Member a restricted **Circle account** on their own Home server ([ADR 0003](adr/0003-circle-account-instead-of-protocol.md)).
  - Jellyfin's own user rules enforce library visibility and the **Circle bitrate cap**.
  - Never use an admin API key.
- Streams are **relayed by the viewer's Home server** ([ADR 0002](adr/0002-stream-relayed-by-home-server.md)).
- **Tailscale runs on the Home servers only**, using node sharing; Headscale is the fallback. TVs and phones need no VPN.
- Above the cap, the owner's server transcodes to H.264/AAC. Below it, the raw file is relayed. A second transcode on the viewer's server is accepted.
- Nothing limits the number of simultaneous streams. A viewer's Home server holds one session per Member and relays every stream under it, so the owner's *Maximum active sessions* does not apply (measured on 12.4: with a limit of 1, two streams play at once and logging in again works).

## Sync

- A Sync runs every 6 h, plus a "Sync now" button.
- `.strm` files are named with their TMDB/TVDB id (e.g. `Dune Part Two (2024) [tmdbid-693134]`). The local Jellyfin then fetches metadata and artwork itself.
- Titles with no TMDB/TVDB id are skipped.
- External subtitle files are downloaded next to the `.strm`: only text ones (SRT, ASS/SSA, WebVTT), only those of the first Copy (the one normally played, so the timing matches), named `Title.lang[.forced][.sdh].ext`. A failed download is retried at the next Sync.
- Jellyfin only notices a `.strm`'s runtime and tracks when it probes it. The plugin fills them in while each title is indexed, chapters included, from the owner's own record of the file, so they show before anyone plays it. It asks for a probe only when that record is not what plays (over the owner's cap) or could not be read, after the library scan, and at the Sync (cap change, new subtitles).
- The owner is told the Home server handles every subtitle, so it never burns one in (which would force a transcode).
- With no Circle bitrate cap, the owner is told there is no bitrate limit either. Left out, Jellyfin's device profile defaults to 8 Mbit/s, and the owner would transcode most 1080p files, and start a transcode for every probe.
- A Catalog that loses more than half of at least 4 titles is held for one Sync, and applied when the next Sync sees the same drop. A Revoked Member still goes at once.
- After each Sync and each library scan, the plugin deletes the Circle items whose `.strm` is gone. Jellyfin does not when a library ends up empty (it treats it as an unmounted disk). A title that comes back gets the same item id, so watched state and favourites are kept.
- The Play URLs carry a per-install secret on top of the loopback check: a reverse proxy or `tailscale serve` on the same host makes outside clients arrive from loopback.
- When the owner renames a title or a series, its `.strm` moves and Jellyfin makes a new item. Jellyfin 12.4 keeps a removed item's user data under its provider keys and gives it to a new item with the same keys. So watched state, favourite and resume position are kept: measured 6 times out of 6 for a renamed movie (`sync.sh` checks it), once for a renamed series. One exception: a path the viewer's server saw before brings back the user data it had then. A re-identified title (another TMDB id) starts unwatched.
- When the owner replaces a file (other tracks, another runtime) or a title starts playing from another file, the next Sync asks the viewer's server to probe it again. Otherwise it keeps the tracks and runtime it probed first.
- A file holding several episodes (`S01E01-E02`) keeps its range in the `.strm` name, so the viewer's Jellyfin lists both episodes.
- Over the owner's cap, the owner's HLS transcode carries one audio track (the owner's default) and no embedded subtitles, image or text. External text subtitles are still copied. Under the cap the raw file carries every track, and the viewer's server picks the audio track and burns in PGS as usual.
- Trickplay and chapter images are never made for Remote titles: Jellyfin skips `.strm` items (`video.IsShortcut` in `TrickplayManager` and `ChapterManager`, 12.4).
- Intro and credits markers come from the owner (Jellyfin's media segments, e.g. made there by Intro Skipper), through a media segment provider: clients then offer *Skip intro* on Remote titles. They are read from the first Copy, the one that plays, so their times match. Jellyfin asks every provider about every title every 12 hours; to spare the owners, a title is only asked about when new, when it plays from another Copy, a day later when it had no markers, or a month later. New titles get theirs right after the scan that adds them (up to 200 per scan).
- Parental ratings come from the viewer's own metadata fetch and work as for local titles. A title without a rating is shown unless *Block items with no rating* is set.
- Several versions of one title on one owner (4K and 1080p files) are one item with several media sources there. The plugin plays the first one the owner can send as is, so under a cap a smaller version is relayed raw rather than the best one transcoded.
- **Choosing a version**: when a title has more than one file in the Circle (two Members, or a 4K and a 1080p file at one), the viewer can pick one in Jellyfin's version list. The title's own `.strm` stays first and automatic (with fallback). Next to it, the Sync writes one `<title> - <member> <4K|Full HD|HD|SD>.strm` per file; its Play URL names the Member, the item and the media source, and plays that file only, with no fallback, since another file is not what was picked. Labels never hold a resolution such as `1080p`: Jellyfin would make that version an episode's main item, which loses its watch state ([spike 04](spikes/04-strm-versions.md)). Each version is probed once, like a title. External subtitles and markers come with the automatic choice only.
- Watch progress stays on the viewer's server, under the viewer's own user. It is not carried over if the viewer later gets their own Copy.

## Membership

- Members are added with a wizard in the plugin page, which checks each step before the next: (1) it makes the friend's Circle account on this server (`circle-<name>`, the ticked libraries only and never the Circle libraries, the Circle bitrate cap, no deleting or downloading) and shows its generated password once; (2) the two Members share their servers on Tailscale; (3) it checks that a Jellyfin answers at the friend's address (`/System/Info/Public`, no login); (4) it logs in with the Circle account the friend made, keeps a token and not the password, and reads the friend's Catalog. Steps 1 and 2 can be skipped when already done. Tailscale sharing itself stays manual: the plugin cannot do it.
- When a Member's Home server moves (a new Tailscale name), **Change the address** keeps the token: it is checked against the new address first, and refused if no Jellyfin answers there or if that Jellyfin does not know the token.
- To remove a Member, delete them in the plugin (their titles disappear at the next Sync), disable their Circle account, and revoke the Tailscale share.

## Distribution

- A public Git repository under GPLv3, with releases and a Jellyfin plugin-repository manifest.

## Delivery order

1. ~~**Spike — forced relay**~~: passed server-side on 12.4 using the `ForceRemoteSourceTranscoding` user policy ([spikes/01-forced-relay.md](spikes/01-forced-relay.md)). Android TV check still pending.
2. ~~Catalog Sync into the Circle libraries, with deduplication~~: done (plugin 0.1.0; `tests/integration/sync.sh`).
3. ~~Relayed playback, with choice of Copy and fallback~~: done. Under the Circle bitrate cap the raw file is relayed; over it, the owner's HLS playlist is relayed, rewritten ([ADR 0005](adr/0005-over-cap-streams-relayed-as-hls.md)). A cap change triggers a re-probe at the next Sync.
4. ~~External subtitles~~: done.
5. ~~Config page~~: done. Member cards with status and detail, Add / Check now / Log in again / Remove, Sync now, and an automatic playback address that follows the server's HTTP port and base URL (editable).

Left: hosting the release (`scripts/release.sh` builds the zip and the repository manifest; install from it and the update from 0.1.0 to 0.2.0 through Jellyfin's *Update Plugins* task are tested), a check on Android TV and mobile clients, and two real machines over Tailscale (including the probe traffic: about one second of each file, read once per Remote title; [spikes/03-probe-load.md](spikes/03-probe-load.md)). The Sync itself handles 12,000 Remote titles in about 5 s.

## Possible improvements

Seen in other tools (2026-12-20 comparison), not planned:

- **A per-Member stream limit** (MSFP has one, with a transcode limit and priority to local users). Today only the Circle bitrate cap protects an owner's upload; with about 4 Members that is enough. A way to do it: each owner publishes a maximum number of streams, and the viewer's Home server refuses a play beyond it.
