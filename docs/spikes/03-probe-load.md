# Spike 03: probe load on the owner

Throwaway; the script is `spikes/03-probe-load/run.py` (run it after `tests/integration/sync.sh`). Question: after a Sync adds many Remote titles, how long does the viewer take to probe them, and what does that cost the owner?

## Setup

- B (the owner) gets a `Load` library of 200 movies: hard links to one 10-minute 1080p clip at 8 Mbit/s (606 MB), with fake ids. The Circle account has no bitrate cap.
- A (the viewer) runs a Sync. The script times it until all 200 titles have a runtime on A, and reads the bytes B sent from `/proc/net/dev`.
- Everything is on one machine, so this measures Jellyfin and the plugin, not a Tailscale link.

## Results (2026-12-18, Jellyfin 12.4)

| Plugin | Time to probe 200 titles | Per title | Owner side |
|---|---|---|---|
| Before the fix | about 37 min (139 done in 25 min) | about 11 s | one ffmpeg **transcode** started and killed per title |
| After the fix | 22 s (after the 60 s scan that lists them) | 0.11 s | no transcode; **7.9 MB** read per title (1.6 GB in all) |

## The bug it found

The relay's device profile left out `MaxStreamingBitrate` and `MaxStaticBitrate`, which Jellyfin's `DeviceProfile` sets to 8 Mbit/s by default. With no Circle bitrate cap, the PlaybackInfo request carried no limit either, so the owner applied that 8 Mbit/s. Every file above it was transcoded, for playback and for each probe: most 1080p and 4K movies. The plugin now sends a 1 Gbit/s limit when there is no cap, and sets the same value in the profile (`MemberClientStreamTests.Without_a_cap_no_bitrate_limit_reaches_the_owner`, plus a 12 Mbit/s check in `tests/integration/sync_check.py`).

## Verdict

**Acceptable.** Probing is a one-time cost per Remote title. It is bounded by what ffprobe reads, about one second of the file at its bitrate (here 7.9 MB at 8 Mbit/s). As an estimate for a real Circle: 1,000 1080p titles at 10 Mbit/s are about 10 GB read once from the owner. Over a 50 Mbit/s upload, that is roughly half an hour, spread over the probe queue. A 4K remux library costs more, in proportion to its bitrate. This still needs a check on two real machines over Tailscale.
