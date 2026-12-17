# Spike 01 — Can we force playback of a `.strm` through the Home server?

Throwaway. It is the decision gate for [ADR 0004](../adr/0004-strm-files-pointing-to-local-plugin.md).

## Question

The plan is that a `.strm` in a **Circle library** points to an HTTP endpoint on the viewer's own **Home server**. Do Jellyfin clients then always stream **through the Home server**, or do some of them fetch the `.strm` URL themselves? Research says jellyfin-web direct-plays an HTTP media source when `Protocol=Http` and `SupportsDirectPlay` is set (`playbackmanager.js`).

## Setup

- Two Jellyfin 12.x servers: **A** (the viewer) and **B** (the owner). For this question a plain LAN or Docker network is enough; Tailscale doesn't change it.
- On B, create a restricted user `circle-a` with access to one movie library.
- On A, create a library "Circle movies" containing `Test (2024) [tmdbid-XXXX].strm`. Test the URL forms below one by one:
  1. B's direct URL: `http://B:8096/Videos/{id}/stream?static=true&ApiKey={circle-a token}`. This is the baseline for what clients do with a remote URL.
  2. A tiny relay on A, reachable at `http://A:8096/...` or a side port. Any stub will do, e.g. a Caddy `reverse_proxy` to option 1.
  3. The same URL as option 2, but at an address the client **cannot** reach (e.g. `http://127.0.0.1:...`). If playback still works, the server is relaying; if it fails, the client fetched the URL itself.

## What to observe

- `POST /Items/{id}/PlaybackInfo` on A, logged in as a normal user: the returned `MediaSources[0]` fields `Protocol`, `Path`, `SupportsDirectPlay`, `SupportsDirectStream`, `SupportsTranscoding`, `TranscodingUrl`, `IsRemote`.
- Whether each client plays option 3: jellyfin-web, Android TV, and one more (Swiftfin, Findroid or webOS).
- The server log on A: is ffmpeg/static relay used, or is no request made?

## Levers to force the relay if clients fetch the URL themselves

- Set `RequiredHttpHeaders` on the media source (jellyfin-web skips direct play when headers are required). This needs an `IMediaSourceProvider` in a stub plugin.
- Set `SupportsDirectPlay=false` through an `IMediaSourceProvider` that replaces the `.strm` source.
- Make the URL resolvable both by the server and by clients, e.g. A's LAN address. This works at home, but it may break for remote clients of A.

## Exit criteria

- **Pass**: with at most one lever applied, all three clients play option 3, i.e. through A. Continue with ADR 0004.
- **Fail**: no lever works on at least jellyfin-web and Android TV. Reopen Q18: placeholder items with `IMediaSourceProvider`, or the separate web app fallback.

## Results (2026-12-16, Jellyfin 12.4 in podman, scripts in `spikes/01-forced-relay/`)

**Verdict: pass, for the server-side part, using a native lever with no plugin needed.** Testing on a real Android TV and a third client is still to do.

1. **The problem is confirmed.** For a `.strm` that points at B, A's `PlaybackInfo` returns `Protocol=Http`, `IsRemote=true`, `SupportsDirectPlay=true`, and `Path` set to B's raw URL, **including the Circle account token**. The jellyfin-web 12.4 bundle (`main.jellyfin.bundle.js`, function deciding direct play) direct-plays such a source whenever the browser declares `RemoteVideo`. Desktop browsers do; Tizen, webOS, Opera TV and Edge UWP don't. So a desktop browser would try `http://jelly-b:8096/...` itself and fail.
2. **`RequiredHttpHeaders` is not a lever on the web.** The bundle tests `!n.RequiredHttpHeaders.length`, but the server sends an object (`{}`), so `.length` is always undefined and the check always passes.
3. **Native lever: the user policy `ForceRemoteSourceTranscoding=true`** on the viewer's local user. `PlaybackInfo` then returns `SupportsDirectPlay=false`, `SupportsDirectStream=false`, and a `TranscodingUrl` on **A** (`/videos/{id}/stream.mkv?...&Static=true...`). Fetching that URL from A returned `206 video/x-matroska`: A relays B's bytes server-side (static relay, no transcode). The decision is made by the server, so every client that follows `PlaybackInfo` (all official ones) should go through A.
4. **One leak remains.** Even with the lever, `PlaybackInfo.MediaSources[].Path` still shows the `.strm` URL to the local viewer. This confirms ADR 0004's choice that the `.strm` must point to a token-free plugin endpoint on A, never to B with a token.

## Follow-ups

- Have the plugin set `ForceRemoteSourceTranscoding=true` on every local user who can see a Circle library, or document it. It also affects Live TV sources, which is acceptable.
- Check on Android TV and one other client (Swiftfin, Findroid or webOS) that playback goes through A: point it at A's dashboard and watch the session.
- **Resolved 2026-12-17 by [ADR 0005](../adr/0005-over-cap-streams-relayed-as-hls.md) (HLS relay over the cap) and by a re-probe with `EnableRemoteContentProbe` at the Sync after a cap change.** Original finding: **Remote titles have no runtime.** Jellyfin does not probe `.strm` targets at scan time, so `RunTimeTicks` is null. When the owner transcodes (over the Circle bitrate cap), the stream doesn't announce its length either. The viewer's server then treats the title as live (`live.m3u8`): HLS clients get no duration and can't seek, and a very short title never starts. Under the cap, the raw file carries its duration once probed. Likely fix: the Sync carries each title's runtime from the owner's Catalog into a `.nfo` next to the `.strm`. Second symptom: the viewer's server keeps what it probed at the first play of a `.strm`. If that first play was over the cap (a live TS with no duration), later plays under the cap are still served as live HLS. The integration test then fails its "raw under the cap" check on a server that previously played over the cap.
