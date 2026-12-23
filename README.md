<p align="center"><img src="docs/images/logo.svg" alt="Jelly Share" width="160"></p>

# JellyShare

A Jellyfin plugin that lets friends, each running their own Jellyfin server, see and play each other's catalogs without copying files: a *Circle* of *Members*, in the spirit of Plex library sharing.

The viewer's server lists the other Members' titles in its *Circle libraries* (as `.strm` files) and relays playback from the owner's server. The design, decisions and vocabulary live in:

- [`docs/install.md`](docs/install.md): **how to install and use it**, with screenshots.
- [`docs/design.md`](docs/design.md): how it works, delivery order, what is left.
- [`GLOSSARY.md`](GLOSSARY.md): domain terms (Circle, Member, Copy, Remote title, Sync…).
- [`docs/adr/`](docs/adr/): architecture decisions.
- [`docs/spikes/`](docs/spikes/): spike reports. [`docs/research/`](docs/research/) holds the background research.

Status: plugin 0.2.0, targets **Jellyfin 12.4** (`net10.0`).

## Layout

| Path | What |
|------|------|
| `src/JellyShare.Core` | Pure logic, no Jellyfin dependency: planning and dedup (`CirclePlanner`), Sync (`CircleSync`), playback and HLS rewrite (`CirclePlayback`), HTTP to other Members (`MemberClient`), `.strm` and subtitle files (`StrmFolder`). |
| `src/Jellyfin.Plugin.JellyShare` | Thin Jellyfin adapters: the scheduled Sync task, the post-scan probe, the `Play` and `Members` API controllers, the config page. |
| `tests/JellyShare.Core.Tests` | xUnit unit tests for Core, and the HTTP contract tests (`ContractTests`, recorded answers in `Contract/<jellyfin version>/`). |
| `tests/contract` | `prepare.py`, which prepares server C for recording a Jellyfin's answers (`ContractRecorder` records them). |
| `tests/matrix.sh` | Every integration suite on one Jellyfin version, from fresh servers. |
| `.github/workflows/ci.yml` | CI: unit and contract tests on every push, the matrix nightly. |
| `tests/integration` | End-to-end test against two real Jellyfin servers in containers. |
| `spikes/` | Throwaway spike scripts. `01-forced-relay` also provides the two test servers used by the integration test. |
| `scripts/dotnet.sh` | Runs the .NET SDK in a container. |

## Prerequisites

- **podman**. No local .NET SDK is needed: `scripts/dotnet.sh` runs `mcr.microsoft.com/dotnet/sdk:10.0` with the repo mounted at `/repo` and a `jellyshare-nuget` volume as the NuGet cache.
- **python3** (standard library only) for the integration test and the spike scripts.
- The `docker.io/jellyfin/jellyfin:12.4` image is pulled on first use. It is also used to generate the test clips with its bundled ffmpeg. Set `JELLYFIN_IMAGE` to run the test servers on another version (`tests/matrix.sh` does).

## Build

```bash
./scripts/dotnet.sh build src/Jellyfin.Plugin.JellyShare -c Release -o /repo/build/plugin
```

Output path is inside the container, so `/repo/build/plugin` lands in `build/plugin/`. The plugin is the two files `Jellyfin.Plugin.JellyShare.dll` and `JellyShare.Core.dll`.

To install it by hand, copy those two files into `<jellyfin config>/plugins/JellyShare_0.2.0.0/` and restart Jellyfin.

## Release

Bump `<AssemblyVersion>` in the plugin's `.csproj`, commit, then push a matching tag:

```bash
git tag v0.2.0.0 && git push origin v0.2.0.0
```

`.github/workflows/release.yml` checks that the tag matches `<AssemblyVersion>`, runs `scripts/release.sh`, and publishes a GitHub release with the zip and `manifest.json`. The manifest starts from the latest release's, so it lists every published version. The Circle's plugin repository is then:

```
https://github.com/jackuse/jelly-share/releases/latest/download/manifest.json
```

To build a release somewhere else, run the script yourself:

```bash
./scripts/release.sh https://example.org/jellyshare "What changed."
```

Builds `build/release/jellyshare_<version>.zip` (the two dlls) and `build/release/manifest.json`, a Jellyfin plugin repository that lists it with its MD5 checksum. The first argument is the address the `build/release/` folder will be served from. The version comes from `<AssemblyVersion>` in the plugin's `.csproj`; bump it before each release. An existing `manifest.json` keeps its older versions.

Upload both files to that address. Users then add `<address>/manifest.json` under **Dashboard → Plugins → Repositories** (see [docs/install.md](docs/install.md)).

## Unit tests

```bash
./scripts/dotnet.sh test tests/JellyShare.Core.Tests
```

They include the HTTP contract tests: `MemberClient`, and `CirclePlayback` over it, replay the answers a real Jellyfin gave to the very calls `MemberClient` makes (address check, login, catalog with a title in two files, playback under and over the cap, the HLS playlists and a segment, a subtitle, markers, a refused token), one folder per version under `tests/JellyShare.Core.Tests/Contract/`. Each folder must give the same result, so a Jellyfin version that renames or drops a field the plugin reads fails there. A call that was not recorded fails too: after changing a request `MemberClient` sends, record again.

`ContractRecorder` records them by running `MemberClient` against server C; `tests/matrix.sh` does it after the integration suites. By hand, on servers that `playback.sh` left running:

```bash
python3 -I tests/contract/prepare.py spikes/01-forced-relay
JELLYSHARE_RECORD_VERSION=<version> JELLYSHARE_RECORD_OWNER=http://localhost:18098 JELLYSHARE_RECORD_PASSWORD=spike-pass \
  ./scripts/dotnet.sh test tests/JellyShare.Core.Tests --filter "FullyQualifiedName~ContractRecorder"
```

One file per request, named by `ContractAnswers.FileName`; the Circle account token is replaced with `recorded-token`.

## Test servers

Three Jellyfin servers on one podman network:

| Server | Role | URL |
|--------|------|-----|
| `jelly-a` | viewer (the plugin runs here) | http://localhost:18096 (also publishes 18099 → 8099, for the non-default port test) |
| `jelly-b` | owner (`bob` in the tests) | http://localhost:18097 |
| `jelly-c` | second owner (`carol`): a second Copy of one title, plus one of its own | http://localhost:18098 |

Create and initialise them with one command:

```bash
./tests/integration/env.sh          # or: env.sh up
```

It creates the three containers if they are not running, waits until both answer, then runs `spikes/01-forced-relay/setup.py`. That script completes the startup wizard and creates the libraries and the test accounts: `admin` and `viewer` on A, `admin` and the Circle account `circle-a` on B. The shared test password is defined in it. It is safe to rerun: running servers are kept, and the setup skips what already exists.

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
2. Generates the test clips on B and C, plus one on A that must not show up as a Remote title.
3. Builds the plugin, installs it on A and restarts A.
4. Runs `sync_check.py`, which drives the servers through the REST API. It prints `PASS`/`FAIL` for each check, then `ALL PASSED`, or exits 1. It works on freshly reset servers too.

What it covers: the Sync and deduplication, subtitles, revoked and re-added accounts, relayed playback under and over the cap, the config page API, the add-a-Member wizard (the Circle account it makes, the address check), two owners with fallback when one is offline, a version chosen per owner (and no fallback for it), removing a Member, a playback address set by hand, A on a non-default HTTP port, a restart in the middle of a Sync, a first Sync during a library scan, and a 12 Mbit/s file relayed raw when there is no cap, the version that fits the cap, an owner renaming a title, a one-session limit, and a Member's new address. It takes about 8 minutes.

```bash
./tests/integration/playback.sh
```

`playback.sh` tests playback features with C as the owner, from its own *Playback* libraries, so the Sync suite's titles are untouched. It generates a movie with two audio tracks, PGS subtitles (written by `make_pgs.py`, since ffmpeg cannot encode PGS) and embedded text subtitles, and a series with a file holding two episodes and a special. It checks an intro marker relayed from the owner (written in C's database, with Jelly Share also installed on C), the audio track choice, PGS burnt in by A, embedded subtitles served as WebVTT, resuming in the playlist, what remains over the cap, a file holding two episodes, specials, next up, a file the owner replaces, and parental ratings. It removes carol from A at the end. About 6 minutes.

```bash
./tests/integration/release.sh
```

`release.sh` builds versions 0.1.0.0 and 0.2.0.0 into `build/release-test/` (never the real `build/release/`), serves it from a `jshare-repo` container on the test network, and adds that repository to B. It installs 0.1.0.0 from the catalog, sets up a Member and a playback address, then lets Jellyfin's *Update Plugins* task move it to 0.2.0.0. It checks that nothing was lost, then uninstalls. About 2 minutes.

```bash
./tests/manual/phase3.sh
```

`phase3.sh` walks you through the checks only a human can run, on real clients and real machines: Android TV, a mobile app, downloads, Kodi with JellyCon, Chromecast, DLNA, SyncPlay, and two machines over Tailscale (start time, the owner's upload, probe traffic). It records pass, fail or skip and a note for each check in `tests/manual/phase3-results.env` (not committed). A re-run offers the previous answers.

## Jellyfin versions

```bash
./tests/matrix.sh 12.4        # or: unstable, 12.5, ... (a tag of docker.io/jellyfin/jellyfin)
```

`matrix.sh` resets the servers on that Jellyfin version, runs `sync.sh`, `playback.sh` and `release.sh`, then records the version's answers into `Contract/<tag>/` and runs the contract tests on them. Run it on 12.4 and on the next version before each release. On 12.4, `git diff` on the recorded folder shows what changed in Jellyfin's answers; for a new version, commit its folder once the plugin works on it. About 20 minutes per version.

## CI

`.github/workflows/ci.yml` runs the unit and contract tests and the release build on every push and pull request. Every night, and when started by hand, it also runs `matrix.sh` on 12.4 and on `unstable` (or the tag given when started by hand), and keeps the server logs and the recorded answers as artifacts.

`spikes/03-probe-load/run.py` measures how long A takes to probe N new Remote titles and what B sends for it ([docs/spikes/03-probe-load.md](docs/spikes/03-probe-load.md)).

The unit tests include a scale test: two Members with 12,000 Remote titles between them (the timings are printed with `--logger "console;verbosity=detailed"`).

## Notes

- Code, comments and docs are in English.
- New features and fixes are written test-first.
- License: GPLv3 (planned, see `docs/design.md` § Distribution).
