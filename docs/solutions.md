# Candidate solutions

Three existing approaches were considered before starting. Sources and details: [research/existing-solutions.md](research/existing-solutions.md). Snapshot as of 2026-12-16.

**Decision:** build our own (option A), borrowing MSFP's design ideas (option B). See [ADR 0001](adr/0001-build-own-plugin-inspired-by-msfp.md).

## A. Build our own

A Jellyfin plugin (and anything else we need) written for our circle of about 4 friends.

- **For:** fits our exact constraints (a small private circle, servers behind CGNAT, everyone shares with everyone); scope stays small; no dependency on a one-month-old protocol or on Jellyfin core governance.
- **Against:** we must write and maintain it ourselves, including a rebuild for each Jellyfin major version (plugins target a specific .NET version: 12.x needs .NET 10).

## B. Adopt / contribute to MSFP (Media Server Federation Protocol)

- Spec: https://github.com/msfp-io/msfp-spec (CC-BY-4.0). Jellyfin plugin: https://github.com/C0PT3R/jellyfin-plugin-msfp (GPL-3.0). Second implementation: Overfin.
- Server-to-server model: pairing by single-use invite code, followed by an out-of-band check of key fingerprints. Each owner chooses which libraries every peer sees, with per-peer limits on streams, transcodes and bitrate.
- Remote titles are matched on TMDB/TVDB and **merged into the local libraries**, so a title held by several servers appears once.
- **Streaming is relayed by the viewer's own server**: the client only ever talks to its own server, which fetches the stream from the peer.
- **For:** closest to what we want; open protocol; already solved pairing, deduplication and relaying.
- **Against:** created 2026-11-16, 0 stars, one maintainer, mostly AI-written, no security review. The protocol has already had a breaking change. It needs Jellyfin 12.0+ and a **public HTTPS endpoint**, which doesn't work behind CGNAT.
- **What we take from it:** relaying through the viewer's own server, merging remote titles into local libraries with TMDB/TVDB deduplication, and per-peer limits.

## C. Jellyswarrm

- https://github.com/LLukas22/Jellyswarrm (GPL-2.0, ~1k stars, v1.0.0 on 2026-11-11, very active; named "most promising" by the Jellyfin project lead when federation was declined in core).
- A Rust reverse proxy that impersonates a single Jellyfin server in front of N upstream servers, merging their libraries. Playback is served from the origin server.
- **For:** mature and active; works with existing clients without any server plugin.
- **Against:** the viewer still needs an account on every friend's server ("N+1 accounts, N+1 URLs"). It is a hub one person runs, holding everyone's credentials. It constantly chases client quirks (webOS, Android TV, Continue Watching). Friends must reach the proxy rather than their own server.
