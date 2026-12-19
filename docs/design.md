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
  - Jellyfin's own user rules enforce library visibility, the **Circle bitrate cap** and the number of streams.
  - Never use an admin API key.
- Streams are **relayed by the viewer's Home server** ([ADR 0002](adr/0002-stream-relayed-by-home-server.md)).
- **Tailscale runs on the Home servers only**, using node sharing; Headscale is the fallback. TVs and phones need no VPN.
- Above the cap, the owner's server transcodes to H.264/AAC. Below it, the raw file is relayed. A second transcode on the viewer's server is accepted.
- The default is 2 simultaneous streams per Circle account; each owner can change it.

## Sync

- A Sync runs every 6 h, plus a "Sync now" button.
- `.strm` files are named with their TMDB/TVDB id (e.g. `Dune Part Two (2024) [tmdbid-693134]`). The local Jellyfin then fetches metadata and artwork itself.
- Titles with no TMDB/TVDB id are skipped.
- External subtitle files are downloaded next to the `.strm`: only text ones (SRT, ASS/SSA, WebVTT), only those of the first Copy (the one normally played, so the timing matches), named `Title.lang[.forced][.sdh].ext`. A failed download is retried at the next Sync.
- Jellyfin only notices a `.strm`'s runtime and subtitle tracks when it probes it: the plugin asks for that probe after each library scan (titles never probed) and at the Sync (cap change, new subtitles).
- The owner is told the Home server handles every subtitle, so it never burns one in (which would force a transcode).
- With no Circle bitrate cap, the owner is told there is no bitrate limit either. Left out, Jellyfin's device profile defaults to 8 Mbit/s, and the owner would transcode most 1080p files, and start a transcode for every probe.
- A Catalog that loses more than half of at least 4 titles is held for one Sync, and applied when the next Sync sees the same drop. A Revoked Member still goes at once.
- After each Sync and each library scan, the plugin deletes the Circle items whose `.strm` is gone. Jellyfin does not when a library ends up empty (it treats it as an unmounted disk). A title that comes back gets the same item id, so watched state and favourites are kept.
- The Play URLs carry a per-install secret on top of the loopback check: a reverse proxy or `tailscale serve` on the same host makes outside clients arrive from loopback.
- Watch progress stays on the viewer's server, under the viewer's own user. It is not carried over if the viewer later gets their own Copy.

## Membership

- Members are added manually: each creates the other's Circle account and shares their server on Tailscale. In the plugin page you then enter the Member's Tailscale address and Circle account credentials. The plugin keeps a token, not the password.
- To remove a Member, delete them in the plugin (their titles disappear at the next Sync), disable their Circle account, and revoke the Tailscale share.

## Distribution

- A public Git repository under GPLv3, with releases and a Jellyfin plugin-repository manifest.

## Delivery order

1. ~~**Spike — forced relay**~~: passed server-side on 12.4 using the `ForceRemoteSourceTranscoding` user policy ([spikes/01-forced-relay.md](spikes/01-forced-relay.md)). Android TV check still pending.
2. ~~Catalog Sync into the Circle libraries, with deduplication~~: done (plugin 0.1.0; `tests/integration/sync.sh`).
3. ~~Relayed playback, with choice of Copy and fallback~~: done. Under the Circle bitrate cap the raw file is relayed; over it, the owner's HLS playlist is relayed, rewritten ([ADR 0005](adr/0005-over-cap-streams-relayed-as-hls.md)). A cap change triggers a re-probe at the next Sync.
4. ~~External subtitles~~: done.
5. ~~Config page~~: done. Member cards with status and detail, Add / Check now / Log in again / Remove, Sync now, and an automatic playback address that follows the server's HTTP port and base URL (editable).

Left: hosting the release (`scripts/release.sh` builds the zip and the repository manifest; install from it is tested), a check on Android TV and mobile clients, and two real machines over Tailscale (including the probe traffic: about one second of each file, read once per Remote title; [spikes/03-probe-load.md](spikes/03-probe-load.md)). The Sync itself handles 12,000 Remote titles in about 5 s.
