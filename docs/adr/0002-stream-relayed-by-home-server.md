# Remote titles are streamed through the viewer's Home server

When a **Member** plays a **Remote title**, their app talks only to their own **Home server**. That server fetches the stream from the owner's **Home server** and passes it on. Only the **Home servers** need to reach each other, which they do over Tailscale. Viewing devices (TVs, phones) need no VPN and need not reach a friend's server through CGNAT. The cost is that every remote stream also uses the viewer's download bandwidth, which is rarely the limit on fibre.

## Considered Options

- **Redirect the app to the owner's server**, as the stalled core PR #16494 does: this saves the viewer's bandwidth, but every viewing device must reach every friend's server, which is impractical behind CGNAT and on TV apps.
- **Headscale instead of Tailscale**: fully open source, but one Member has to host it. We keep it as the fallback if Tailscale's free node sharing stops being suitable.
