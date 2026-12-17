# Build our own sharing plugin, inspired by MSFP

Friends in the circle each run their own Jellyfin server and want each other's titles to appear in their usual Jellyfin apps. We decided to build our own solution for this private circle of about 4 friends. We will not adopt the MSFP plugin or Jellyswarrm, but we reuse MSFP's design ideas: remote titles merged into local libraries and streaming relayed by the viewer's own server.

## Considered Options

- **Adopt / contribute to MSFP**: the closest fit, but it is one month old with a single maintainer and no security review. It also requires a public HTTPS endpoint, which our CGNAT-bound servers cannot provide.
- **Jellyswarrm**: mature, but it keeps one account per friend's server and is a hub one person runs, holding everyone's credentials. Friends would use the proxy instead of their own server.

Details: [docs/solutions.md](../solutions.md).
