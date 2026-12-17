# JellyShare

A Jellyfin plugin that lets friends, each running their own Jellyfin server, see and play each other's catalogs without copying files: a *Circle* of *Members*, in the spirit of Plex library sharing.

The viewer's server lists the other Members' titles in its *Circle libraries* (as `.strm` files) and relays playback from the owner's server. The design, decisions and vocabulary live in:

- [`docs/design.md`](docs/design.md): how it works, delivery order, what is left.
- [`GLOSSARY.md`](GLOSSARY.md): domain terms (Circle, Member, Copy, Remote title, Sync…).
- [`docs/adr/`](docs/adr/): architecture decisions.
- [`docs/spikes/`](docs/spikes/): spike reports. [`docs/research/`](docs/research/) holds the background research.

Status: plugin 0.1.0, targets **Jellyfin 12.4** (`net10.0`).

## Layout

| Path | What |
|------|------|
| `src/JellyShare.Core` | Pure logic, no Jellyfin dependency: planning and dedup (`CirclePlanner`), Sync (`CircleSync`), playback and HLS rewrite (`CirclePlayback`), HTTP to other Members (`MemberClient`), `.strm` and subtitle files (`StrmFolder`). |
| `src/Jellyfin.Plugin.JellyShare` | Thin Jellyfin adapters: the scheduled Sync task, the post-scan probe, the `Play` and `Members` API controllers, the config page. |
| `tests/JellyShare.Core.Tests` | xUnit unit tests for Core. |
| `tests/integration` | End-to-end test against two real Jellyfin servers in containers. |
| `spikes/` | Throwaway spike scripts. `01-forced-relay` also provides the two test servers used by the integration test. |
| `scripts/dotnet.sh` | Runs the .NET SDK in a container. |

## Prerequisites

- **podman**. No local .NET SDK is needed: `scripts/dotnet.sh` runs `mcr.microsoft.com/dotnet/sdk:10.0` with the repo mounted at `/repo` and a `jellyshare-nuget` volume as the NuGet cache.
- **python3** (standard library only) for the integration test and the spike scripts.
- The `docker.io/jellyfin/jellyfin:latest` image is pulled on first use. It is also used to generate the test clips with its bundled ffmpeg.

## Build

```bash
./scripts/dotnet.sh build src/Jellyfin.Plugin.JellyShare -c Release -o /repo/build/plugin
```

Output path is inside the container, so `/repo/build/plugin` lands in `build/plugin/`. The plugin is the two files `Jellyfin.Plugin.JellyShare.dll` and `JellyShare.Core.dll`.

To install it by hand, copy those two files into `<jellyfin config>/plugins/JellyShare_0.1.0.0/` and restart Jellyfin.

## Unit tests

```bash
./scripts/dotnet.sh test tests/JellyShare.Core.Tests
```

## Test servers

Two Jellyfin servers on one podman network:

| Server | Role | URL |
|--------|------|-----|
| `jelly-a` | viewer (the plugin runs here) | http://localhost:18096 |
| `jelly-b` | owner (its catalog is shared) | http://localhost:18097 |

Create and initialise them with one command:

```bash
./tests/integration/env.sh          # or: env.sh up
```

It creates the two containers if they are not running, waits until both answer, then runs `spikes/01-forced-relay/setup.py`. That script completes the startup wizard and creates the libraries and the test accounts: `admin` and `viewer` on A, `admin` and the Circle account `circle-a` on B. The shared test password is defined in it. It is safe to rerun: running servers are kept, and the setup skips what already exists.

Server data and media go to `spikes/01-forced-relay/{data,media}/`, which git ignores.

| Command | Effect |
|---------|--------|
| `env.sh` / `env.sh up` | Create if needed, then initialise. |
| `env.sh reset` | Delete both servers and their data, then `up` from scratch. Needed when A keeps a stale probe from an earlier run. |
| `env.sh down` | Remove both containers, keep the data. |

## Integration test

```bash
./tests/integration/sync.sh > "${TMPDIR:-/tmp}/int.log" 2>&1
grep -E "FAIL|ALL" "${TMPDIR:-/tmp}/int.log"
```

`sync.sh` does everything, in this order:
1. Runs `env.sh up`, so the servers are created and initialised if needed.
2. Generates the test clips on B, plus one on A that must not show up as a Remote title.
3. Builds the plugin, installs it on A and restarts A.
4. Runs `sync_check.py`, which drives both servers through the REST API. It prints `PASS`/`FAIL` for each check, then `ALL PASSED`, or exits 1.

**Known issue:** right after `env.sh reset`, the first run fails at "A indexed 4 Remote titles". The Sync writes the `.strm` files and creates the Circle libraries, but the library scan it queues does not index them. The second run passes.

## Notes

- Code, comments and docs are in English.
- New features and fixes are written test-first.
- License: GPLv3 (planned, see `docs/design.md` § Distribution).
