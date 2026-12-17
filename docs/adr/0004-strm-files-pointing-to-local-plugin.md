# Remote titles are .strm files pointing to our plugin on the Home server

The plugin writes **Remote titles** as `.strm` files into dedicated **Circle libraries**. Each file holds a URL to a playback endpoint of the plugin on the viewer's own **Home server**. At play time, that endpoint picks the best available **Copy** and relays the stream.

`.strm` items behave as first-class movies and episodes in every Jellyfin client. Because the URL is local, **Circle account** tokens never appear in files or in clients, and the fallback between Copies happens when you press play rather than at sync time.

## Considered Options

- **Channels (`IChannel`)**: their content sits in a separate "Channels" area with weaker client support.
- **Placeholder items with an `IMediaSourceProvider`**: no files on disk, but more code and more reliance on Jellyfin internals.
- **`.strm` holding the friend's URL directly**: this leaks the token, and Jellyfin clients may try to fetch the URL themselves, which a TV cannot do over Tailscale.

## Consequences

- jellyfin-web plays an HTTP media source directly when it can, and `PlaybackInfo` reveals the `.strm` URL to local users. The relay is forced with Jellyfin's native user policy `ForceRemoteSourceTranscoding`, which makes the server return a relayed `TranscodingUrl` on the Home server (validated in [spike 01](../spikes/01-forced-relay.md)). The `.strm` URL must carry no secret.
- Codec information is unknown until the first play, because Jellyfin does not probe `.strm` targets during a library scan.
