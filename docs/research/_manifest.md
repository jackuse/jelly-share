# Research manifest — Jellyfin friend catalog sharing

Goal: understand the context before designing a solution where friends, each with their own Jellyfin server, can see (and possibly stream) each other's catalogs without copying files — similar to Plex library sharing.

| # | Slug | Question | Status |
|---|------|----------|--------|
| 1 | plex-sharing-model | How does Plex friend/library sharing actually work (identity, discovery, streaming path, relay, restrictions)? | done |
| 2 | jellyfin-api-capabilities | What do Jellyfin's API, auth, user model, plugin system and streaming endpoints allow? | done |
| 3 | existing-solutions | What already exists (Jellyfin plugins, federation projects, feature requests, Emby, other)? | done |
| 4 | networking-identity | Networking (NAT/CGNAT, relays, overlay VPNs, reverse proxies) and cross-server identity options, plus legal/ToS risks | done |

## Wave 2 — architecture review (2026-12-16)

| # | Slug | Question | Status |
|---|------|----------|--------|
| 5 | architecture-walk | Where does the plugin code (src/, tests/) show friction: shallow modules, leaking seams, logic without locality, untested parts? | done |

## Wave 3 — architecture review for Jellyfin upgrades (2026-12-20)

| # | Slug | Question | Status |
|---|------|----------|--------|
| 6 | jellyfin-coupling-walk | Where does the code (src/, tests/) depend on Jellyfin, server-side (plugin API) and over HTTP (Members' servers), and where does that coupling make a Jellyfin upgrade costly: shallow modules, leaking seams, missing tests? | done |
