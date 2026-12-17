# Spike 02: can the viewer's server use the owner's HLS playlist as a `.strm` source?

Throwaway; the script is `spikes/02-hls-relay/run.py`. Decision gate for relaying over-cap streams as HLS instead of a live MPEG-TS stream (see spike 01 follow-ups).

## Setup

- B (the owner) is asked, as the Circle account with `MaxStreamingBitrate=200000`, for an HLS transcode.
- A `.strm` on A (the viewer) points straight at B's variant playlist (`main.m3u8`).
- The viewer's user has `ForceRemoteSourceTranscoding`.

## Results (2026-12-17, Jellyfin 12.4)

| Clip | B playlist | A source | A playlist | Seek |
|---|---|---|---|---|
| 5 s | VOD, 2 segments, `ENDLIST` | `Container=hls`, `RunTimeTicks=50230000` | `main.m3u8`, VOD, 2 segments | last segment: 0.3 s |
| 60 s | VOD, 21 segments, `ENDLIST` | `Container=hls`, `RunTimeTicks=600230000` | `main.m3u8`, VOD, 21 segments | segment at 2/3: 1.5 s |

**Verdict: pass.** With an HLS VOD source, A knows the duration, serves a normal (non-live) playlist, and seeking works. The live-TS problem from spike 01 goes away.

## Consequence for the plugin

Over the cap, the Play endpoint returns B's variant playlist with every segment URL rewritten to a token-free, loopback-only plugin URL. That URL relays the segment from B and adds the Circle account token on the server side.
