# Over-cap streams are relayed as the owner's HLS playlist, rewritten

When a Copy exceeds the owner's **Circle bitrate cap**, the owner's **Home server** transcodes. We relay that transcode as the owner's HLS VOD playlist, with every segment URL rewritten to go through our plugin, rather than as one continuous MPEG-TS stream. A continuous transcode carries no duration, so the viewer's server treated it as live: no runtime and no seeking, and very short titles never started. An HLS VOD playlist states the duration, and its segments can be fetched in any order. [Spike 02](../spikes/02-hls-relay.md) showed the viewer's server then plays the title normally and can seek.

## Considered Options

- **Continuous MPEG-TS transcode** (the first implementation): simplest, but plays as live with no seeking.
- **Accept the limitation and ask owners for a high cap**: cheap, but 4K remuxes would still exceed most caps.
- **Serve the raw file when the viewer's server probes and the transcode when it plays**: there is no reliable way to tell the two requests apart.
