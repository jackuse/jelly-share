# Jellyfin coupling walk (2026-12-20)

Status: done

Scope: where coupling to Jellyfin (in-process plugin API and Members' HTTP API) makes a Jellyfin version upgrade costly or risky; shallow modules and leaking seams.

## Raw observations (appended while reading)

### What changed since architecture-walk.md (2026-12-16)

- Its candidate 1 (Sync pass in Core) is done: `src/JellyShare.Core/CircleSync.cs` now owns the pass; `CircleSyncTask` is an adapter (CircleSyncTask.cs:55-100).
- Its candidate 2 (Copy index) exists as `src/JellyShare.Core/CopyIndex.cs`, read by Play, probe and segments.
- Its candidate 5 (`Plugin.Instance`) was not done and has spread: Plugin.Instance is now read in CircleSyncTask.cs:57, CircleProbe.cs:57, CircleSegments.cs:41 and :47, plus the controllers (see below).
- `Plugin.Members()` (Plugin.cs:50-51) now centralises the base-URL normalisation the old review found duplicated.

### Plugin assembly, in-process Jellyfin API

- The plugin assembly has 5 Jellyfin-facing classes outside the controllers: `Plugin` (BasePlugin, IHasWebPages), `CircleSyncTask` (IScheduledTask), `CircleProbeTask` (ILibraryPostScanTask), `CircleSegmentProvider` (IMediaSegmentProvider, registered through IPluginServiceRegistrator, CircleSegments.cs:15-19), `CircleCleanup` (static helper over ILibraryManager). None has a unit test: tests/JellyShare.Core.Tests references only JellyShare.Core (checked csproj below).
- "Is this item a Remote title?" is decided 4 times with 2 rules: `path.StartsWith(circleRoot)` with no separator at CircleSyncTask.cs:139, CircleProbe.cs:70, CircleSegments.cs:41; with a trailing separator at CircleCleanup.cs:22. The segment provider also requires `.strm` (CircleSegments.cs:42). Jellyfin item kinds queried differ too: Movie+Episode (CircleSyncTask.cs:131, CircleProbe.cs:66) vs Movie+Episode+Season+Series (CircleCleanup.cs:25).
- Jellyfin quirks the plugin relies on, and where each is written down:
  - Task queue drops queued tasks when any task completes: only in an XML comment, CircleSyncTask.cs:102-106; the wait loop polls `ScheduledTasks` by the magic key "RefreshLibrary" (CircleSyncTask.cs:115), a Jellyfin-internal task key, every 2 s with no timeout.
  - Empty library treated as unmounted disk, items kept: CircleCleanup.cs:8-12 and docs/design.md (Sync section). Covered by integration only.
  - `.strm` never probed by Jellyfin: CircleProbe.cs:12-15, ADR 0004 consequences, design.md.
  - Version write ordering (title's own .strm must be scanned alone before its versions, or a renamed title's watch state goes to a version): CircleSyncTask.cs:80-90 comment + spike 04; it causes a full `ValidateMediaLibrary` inside the Sync and a second `sync.RunAsync`.
  - User data carried by provider keys across a rename: design.md only (and sync.sh); no code depends on it explicitly, but it is the reason the ordering above exists.
  - IsShortcut skips trickplay/chapters: design.md only; no code, just a behaviour we get for free. Nothing would tell us if a new Jellyfin started making trickplay for .strm (an expensive remote read).
  - `ForceRemoteSourceTranscoding` user policy forces the relay: ADR 0004 + spike 01; code at CircleSyncTask.cs:166-189 mutates every user's policy via `GetUserDto(user, null).Policy` then `UpdatePolicyAsync` (a DTO round-trip used as a write model).
  - Media segment provider contract: Jellyfin asks every provider every 12 h; "return existing segments = no change" (CircleSegments.cs:64) relies on the manager's diffing semantics. Segment type mapped by `Enum.TryParse<MediaSegmentType>` of the owner's string (CircleSegments.cs:68) - a quiet coupling between remote and local enum names.
- `CircleProbeTask.Run` also does cleanup (CircleProbe.cs:62), so the class name hides one of its three jobs (cleanup, probe, markers).

### Size of the in-process surface (counted)

- `src/JellyShare.Core` has no package or project reference at all (JellyShare.Core.csproj) - all Jellyfin.Controller use is in the plugin assembly. That split is the codebase's best asset for upgrades.
- The plugin assembly imports 21 distinct Jellyfin namespaces across 9 files (`grep '^using MediaBrowser|Jellyfin.Data|Jellyfin.Database'`). Most-used: `MediaBrowser.Controller.Library` (5 files), `.Entities` (4), `.Configuration` (3), `Jellyfin.Data.Enums` (3). One import, `Jellyfin.Database.Implementations.Enums` (CircleSegments.cs:1), is a database-layer namespace (not verified here whether it is stable across majors); namespace moves are the cheapest but noisiest upgrade breakages.
- Upgrade-sensitive concrete calls (concrete classes and multi-argument manager methods, the kind most likely to change shape in a major): `new DirectoryService(fileSystem)` + `MetadataRefreshOptions` + `EnableRemoteContentProbe` (CircleProbe.cs:18-27); `IMediaSegmentManager.RunSegmentPluginProviders(item, libraryOptions, forceOverwrite, ct)` (CircleProbe.cs:92); `IMediaSegmentProvider` shape (CircleSegments.cs:26-76); `AddVirtualFolder(name, CollectionTypeOptions, LibraryOptions, bool)` (CircleSyncTask.cs:228); `GetUserDto(user, null).Policy` + `UpdatePolicyAsync` (CircleSyncTask.cs:180-185, WizardController.cs:79-101); `InternalItemsQuery` (CircleSyncTask.cs:129, CircleProbe.cs:64, CircleCleanup.cs:23); `DeleteItem(item, DeleteOptions)` (CircleCleanup.cs:40); `ITaskManager.ScheduledTasks` + `TaskState` + the internal key "RefreshLibrary" (CircleSyncTask.cs:115); `VirtualFolderInfo.ItemId` parsed as Guid (CircleSyncTask.cs:175).
- The wizard's Circle account policy (WizardController.cs:79-101) sets 20 `UserPolicy` fields by hand. A new Jellyfin permission defaults to whatever `CreateUserAsync` gives (comment at :74-75 says a new user "may read every library"); a new permission that defaults to *allowed* would be granted silently to every Circle account. Nothing checks the policy after an upgrade. This is a security-relevant upgrade risk, not just a compile risk.

### Shallow / duplicated pieces in the plugin (deletion test)

- `Plugin.Members()` (Plugin.cs:50-51) is the right module but is bypassed: PlayController.cs:50 and :70 and MembersController.cs:57 rebuild `new Member(..., new Uri(BaseUrl.EndsWith('/') ? ... ), Token)` by hand; base-URL slash normalisation appears 7 times (Plugin.cs:51, PlayController.cs:50, :70, MembersController.cs:57, :78, :114, WizardController.cs:120).
- `new MemberClient(_http.CreateClient(), DeviceId)` is built at 8 call sites (CircleSyncTask.cs:60, CircleSegments.cs:60, PlayController.cs:49, :69, MembersController.cs:58, :82, :120, WizardController.cs:126).
- `Plugin.Instance` is read 17 times in 7 files. CircleController.cs:38/58 and MembersController.cs:43/93/130/131/143/147 use `Plugin.Instance!` (null-forgiving) while CircleProbe.cs:57 and CircleSegments.cs:41/47 guard against null - two policies for the same dependency.
- `CircleProbe` (CircleProbe.cs:16-28) is a 1-method static: by the deletion test it is shallow, but deleting it would copy the probe recipe (FullRefresh, no images, EnableRemoteContentProbe) into 2 callers. It earns its keep as the one place that knows *how to ask Jellyfin to probe a .strm*; it should grow, not go.
- `CircleCleanup` (CircleCleanup.cs) is deep for its size (missing-root guard, children-first order, already-deleted skip). Keep.

### HTTP API of Members' servers (MemberClient and around it)

- DTO knowledge is mostly in one place: all wire records are private to MemberClient (MemberClient.cs:401-437), all query strings are built there (:90, :109, :143, :319, :338, :371), auth header in one method (:395-399). Good locality.
- But `ItemDto` is reused for `Users/Me` (a UserDto on the wire, :87, :264) and for `AuthenticateByName`'s `User` (:403), only to read `Id` and `Policy`. A Jellyfin change to the user shape would be read through a record named for items.
- Auth travels three ways: the `MediaBrowser` header (:395-399, with a hard-coded `Version="0.1.0"`, :397, unchanged since the 12-16 review), the `ApiKey=` query parameter added by hand for streams and playlists (:109, :176-177), and whatever token Jellyfin itself embeds in `TranscodingUrl` (WithToken skips adding one if present, :177). If a Jellyfin version renames or drops query-string auth for streams/HLS (not verified against Jellyfin's changelog here), three spots break.
- Jellyfin enum values are matched as strings: `"Movie"`, `"Episode"` (:288, :292), `"Virtual"` LocationType (:276), `"Video"`/`"Subtitle"` stream types (:330, :361), and the segment type names mapped back with `Enum.TryParse<MediaSegmentType>` on the viewer side (CircleSegments.cs:68).
- The exception filter that decides Offline vs. Revoked is copied 6 times with different exception lists (:51, :68-75, :125-132, :158, :170, :340) - e.g. `UriFormatException` only at :170, `InvalidOperationException` not at :158. The classification is the domain rule (GLOSSARY: Offline/Revoked), but its implementation is per method.
- `OpenAsync` calls `Users/Me` on every play (:87) to re-read the cap: one more request per play and one more contract surface per play.
- **HTTP knowledge leaks out of MemberClient into CirclePlayback**: CirclePlayback.cs:167-213 knows Jellyfin's HLS URL layout - segments live under `videos/{itemId}/...` (:207), item ids appear dashed or plain (:212, matching the recorded `TranscodingUrl` `/videos/68ff1626-6b5f-...` vs plain ids in items.json), and the token is a query parameter named `ApiKey` or `api_key` (:197). MemberClient separately knows `ApiKey` (:177). This is a seam leak: a Jellyfin change to HLS paths breaks the "domain" module, and its tests use hand-written playlists (CirclePlaybackTests.cs:53, :58, :107) rather than the recorded one.

### Contract tests vs. integration only

ContractTests.cs (5 theories x 2 versions) replays MemberClient against recorded answers. Covered: login, Catalog read (movie + episodes, Media summary, two-episode range), under-cap stream URL, over-cap master->variant follow, intro marker.

Not covered by the contract (verified against Contract/*/ and record.py):
- **Recorder and client drift apart.** record.py re-declares the relay DeviceProfile (record.py:17-27, comment "MemberClient.RelayProfile") and the Items query (record.py:39-40). They already differ: record.py asks `fields=ProviderIds,MediaStreams`, MemberClient asks `fields=ProviderIds,MediaStreams,MediaSourceCount` (MemberClient.cs:371). Recorded items.json contains 0 occurrences of `MediaSourceCount` in both 12.4 and unstable. So the multi-file path (MemberClient.cs:282-285, :316-324, the Versions feature committed in 7df4270) never runs in the contract test, and `Items?ids=...&fields=MediaSources` is answered with the plain items.json by the fake (ContractTests.cs:48).
- `System/Info/Public` (ProbeAsync, wizard step 3), external subtitle download path `Videos/{id}/{id}/Subtitles/{index}/Stream.{ext}` (MemberClient.cs:338), the 401/403 answers that mean Revoked, a stream with a chosen `mediaSourceId` (version), and the segment fetch through `OpenPathAsync` + `CirclePlayback.Rewrite/IsUnderItem` are not recorded. Their only real-Jellyfin coverage is the integration matrix (sync_check.py 586 lines, playback_check.py, about 20 min per version).
- Recorded but not asserted: both recorded master playlists carry `SubtitleStreamIndex=3&...&SubtitleMethod=Encode` (Contract/12.4/master.m3u8, Contract/unstable/master.m3u8), i.e. in the recording the owner burns in a subtitle over the cap. design.md says the relay profile stops the owner burning subtitles in. Possibly a harmless artefact of the recorder (no explicit SubtitleStreamIndex sent), possibly real; no test pins either way. Worth one look, not a claimed bug.
- Note: Contract/unstable/ids.json records server version 13.0.0 - the "next version" is a major bump, so the in-process API is the bigger risk for the next upgrade, not the HTTP one.

### In-process quirks: where written, what proves them

| Quirk the plugin relies on | Written in | Code that depends on it | Proven by |
|---|---|---|---|
| Queued tasks dropped when any task completes | CircleSyncTask.cs:102-106 comment; playback_check.py:27-29 (harness) | CircleSyncTask.cs:107-124 (poll "RefreshLibrary" every 2 s, no timeout) | sync_check.py:279-305 |
| Empty library = unmounted disk, items kept | CircleCleanup.cs:8-12; design.md Sync | CircleCleanup.RemoveGone, called from CircleSyncTask.cs:77 and CircleProbe.cs:62 | sync_check.py:106 (Revoked drops titles) |
| `.strm` never probed by a scan | ADR 0004; CircleProbe.cs:12-15; design.md | CircleProbe, CircleProbeTask, Reprobe (CircleSyncTask.cs:195-211) | integration (runtime/subtitle checks) |
| Version `.strm` must be scanned after its title's own `.strm`, or watch state moves | CircleSyncTask.cs:80-90; CircleSync.cs:160-162; spike 04 | two-pass Sync with an inline `ValidateMediaLibrary` (CircleSyncTask.cs:85-89) | sync_check.py:405+ |
| No "1080p"-like label in version names | CirclePlanner.cs:94-97; spike 04 | CirclePlanner.Quality | unit (string) + integration |
| User data carried by provider keys across rename | design.md only | none explicit (motivates the two-pass rule) | sync_check.py:535-573 |
| `IsShortcut` skips trickplay/chapters for .strm | design.md only | none | **nothing** - a Jellyfin that starts making trickplay for .strm would read whole remote files through the relay, silently |
| `ForceRemoteSourceTranscoding` forces the relay | ADR 0004, spike 01 | CircleSyncTask.cs:166-189 | sync_check.py step 3 |
| Media segment provider: returning existing segments = "no change"; asked every 12 h | CircleSegments.cs:22-24, :64; CircleMarkers.cs:30-32 | CircleSegmentProvider | playback_check.py (markers) |
| A new user may read every library until restricted | WizardController.cs:74-75 | the 20-field policy write :79-101 | integration wizard section (sync_check.py:325+) checks the account, not every policy field |

The quirks are documented well but scattered across XML comments, design.md bullets, spikes and test comments. There is no single list an upgrader can walk; and when the matrix fails on a new version, nothing maps the failing check back to the quirk.

### Version pins

The supported Jellyfin version is stated in 7 un-linked places: csproj:15-16 (`Jellyfin.Controller`/`Jellyfin.Model` 12.4.0), scripts/release.sh:19 (`TARGET_ABI="12.4.0.0"`), .github/workflows/ci.yml:41, tests/integration/env.sh:19, spikes/01-forced-relay/up.sh:6, tests/matrix.sh:9 default, and the Contract/12.4 folder. The integration harness imports its helpers from a spike folder (`spikes/01-forced-relay/setup.py`, used by sync_check.py:5, playback_check.py:8, release_check.py:9, record.py:10-11), so test infrastructure lives in a spike.

### Things that are fine - leave alone

- The Core / plugin split: Core has no Jellyfin assembly reference; Sync, planning, playback fallback, markers policy, probe plan, Copy index and state are all unit-tested in Core.
- `ICatalogSource` / `ICopyStreams` / `IMarkerSource` (CatalogSource.cs, CirclePlayback.cs:47-57, CircleMarkers.cs): real seams with two adapters each (MemberClient, test fakes). Do not add more interfaces on top.
- Wire DTOs private to MemberClient, one auth method - keep that locality, and extend it (see candidate 2) rather than add a DTO layer.
- `CircleCleanup`, `StrmFolder`, `CatalogCache`: deep for their size.
- `PlayLinks` (Core) as the single writer of Play URLs; route constant in `CircleSync.PlayRoute` used by PlayController's `[Route]` (PlayController.cs:17). Minor: the `c`/`i`/`v` query names are written in PlayLinks.cs:32, parsed in ProbePlan.cs:41 and bound in PlayController.cs:36-38 - three places, but all ours, not Jellyfin's.
- configPage.html: jellyfin-web coupling (`ApiClient.ajax/getUrl`, `Dashboard.*`, `emby-*` elements, `pageshow`) is funnelled through a 6-line helper (configPage.html:188-193) and guarded. Good enough.
- The CI split (unit + contract on every push; 3-server matrix nightly on 12.4 + next tag, tests/matrix.sh) is the right shape. CI has never run on a remote yet (memory note), so treat it as untested infrastructure.
- Planner naming rules that encode Jellyfin's naming conventions (`[tmdbid-…]` folders, `Season 01`, `S01E01-E02`, `Name - label.strm` grouping, `Title.lang.forced.sdh.ext`) all sit in CirclePlanner/CircleSync with unit tests on the strings. Locality is fine; only their *interpretation* by Jellyfin needs the matrix.

## Candidate deepenings, ranked for Jellyfin upgrades

No interface signatures; each says what the module should hide.

### 1. One "Jellyfin host" adapter for everything the plugin does inside Jellyfin, with the orchestration moved to Core

- **Files**: CircleSyncTask.cs:55-234 (OwnTitles :127-164, ForceRelayAsync :170-189, Reprobe :195-211, EnsureLibrariesAsync :214-234, scan wait/queue :107-124, two-pass versions :80-90); CircleProbe.cs:16-97; CircleCleanup.cs; CircleSegments.cs:40-42; WizardController.cs:58-111, :128-133.
- **What hurts on an upgrade**: the in-process API calls are spread over 7 files and interleaved with the *order* of operations that encodes quirks (cleanup before ensure-libraries, wait for "RefreshLibrary" before queueing, scan-then-second-Sync for versions, re-probe merge). A compile break in one call forces reading the whole task; a behaviour change (scan queue, user-data carry-over) is only seen in the 20-minute matrix, because none of this is reachable from the unit tests. The "is this a Remote title" predicate exists 4 times with 2 rules (CircleSyncTask.cs:139, CircleProbe.cs:70, CircleSegments.cs:41 without separator; CircleCleanup.cs:22 with one).
- **Candidate deepening**: one plugin-side module that is the only code touching ILibraryManager / IUserManager / ITaskManager / IProviderManager / IMediaSegmentManager, offering Circle-level verbs (own titles, ensure Circle libraries, force relay for users who see them, scan and wait until it really ran, probe these .strm, remove gone items, list unprobed Remote titles, is-Remote-title). The *sequencing* - what a Sync does after writing files, what a post-scan pass does - moves into Core next to CircleSync, against an in-memory host, so "versions withheld -> scan -> second pass", "cleanup before scan", "re-probe only indexed paths" become unit tests. On upgrade, compile breaks land in one file, and behaviour changes are pinned by Core tests of the sequence plus a few matrix checks of the adapter.
- **Dependency category**: Jellyfin host is true external for tests (cannot run in-process without a server) -> ports & adapters with two adapters (real Jellyfin, in-memory fake). Justified: two adapters really exist.
- **Payoff**: highest. The next tag recorded is 13.0.0 (Contract/unstable/ids.json), a major: the in-process surface is where it will break.

### 2. Make MemberClient the whole Jellyfin-HTTP adapter, and make the contract recorder use it

- **Files**: MemberClient.cs (auth :395-399, `ApiKey` :109, :176-177, error filters :51/:68-75/:125-132/:158/:170/:340, DTO reuse :403, :87, :264); CirclePlayback.cs:167-213 (HLS path layout, dashed ids, `ApiKey`/`api_key`); tests/contract/record.py:17-27, :39-40; ContractTests.cs:38-58.
- **What hurts on an upgrade**: Jellyfin HTTP knowledge sits in two Core modules, not one: CirclePlayback knows that segments live under `videos/{id}`, ids come dashed, and tokens are `ApiKey`/`api_key`. The recorder re-declares the device profile and query strings and has already drifted (no `MediaSourceCount`, so the multi-file/version path is not contract-tested in either recorded version). Five calls are never recorded (System/Info/Public, subtitle stream, 401 answers, chosen mediaSourceId, segment relay). So the "fast" upgrade signal (contract tests) is green for things only the 20-minute matrix checks.
- **Candidate deepening**: (a) move HLS URL knowledge into MemberClient: it hands CirclePlayback opaque, already-validated segment references and takes them back, so CirclePlayback does fallback and rewriting of *our* URLs only. (b) one place classifies "what did the Member's server answer" into Reachable/Offline/Revoked for every call. (c) record by running MemberClient itself through a recording HttpMessageHandler against server C (instead of a Python re-implementation), so the recorded set is exactly the calls the plugin makes, and a new call is recorded automatically; then replay CirclePlayback's rewrite + segment check against the recorded variant.m3u8. While there, decide whether the recorded `SubtitleMethod=Encode` in master.m3u8 is expected.
- **Dependency category**: remote-owned, ports & adapters (MemberClient is the adapter; ICatalogSource/ICopyStreams/IMarkerSource already are the ports).
- **Payoff**: high, cheap. Makes the contract test the true first signal on a new Jellyfin.

### 3. A Circle context in DI instead of `Plugin.Instance` + per-call recipes

- **Files**: Plugin.cs:17, :38, :50-61; PlayController.cs:47-52, :67-71, :81; MembersController.cs:43, :57-58, :78-84, :114-120, :130-147; CircleController.cs:38, :58; WizardController.cs:126, :131; CircleSyncTask.cs:57-63; CircleProbe.cs:57; CircleSegments.cs:41, :47, :60; registrator at CircleSegments.cs:15-19.
- **What hurts on an upgrade**: plugin bootstrapping (BasePlugin ctor, IPluginServiceRegistrator, controller DI) is part of the plugin API that changes; today each of 7 files reaches the singleton itself (17 reads, two null policies), and 8 sites rebuild MemberClient, 7 normalise base URLs. Controllers stay untestable without Jellyfin.
- **Candidate deepening**: the existing `PluginServices` registrator also registers one Circle context that hands out the Members (already joined to their connection details), the Member client, PlayLinks and the data folder. Tasks, controllers and the segment provider receive it. Previous review rated this "speculative"; since then PlayController, WizardController, CircleProbeTask and the segment provider added 4 more readers, so it is now worth doing, and it is the natural home for candidate 1's adapter.
- **Dependency category**: in-process.
- **Payoff**: medium; mostly mechanical; enables testing controllers with a fake context.

### 4. Pin the Circle account policy as a checked contract

- **Files**: WizardController.cs:72-111.
- **What hurts on an upgrade**: the Circle account is a restricted Jellyfin user built by setting 20 UserPolicy fields after `CreateUserAsync`. A new Jellyfin permission field is not set by us; if it defaults to allowed, every new Circle account gets it, unnoticed. Existing accounts are not re-checked at all.
- **Candidate deepening**: one module owns "what a Circle account may do" as a whitelist, verifies the policy read back after writing it (and at each Sync for existing `circle-*` users), and a matrix check diffs the full policy JSON of a fresh Circle account against a recorded one per Jellyfin version, the way Contract/ does for HTTP answers.
- **Dependency category**: in-process (IUserManager), checked via the remote HTTP surface in the matrix.
- **Payoff**: medium-high on security, low effort.

### 5. One list of Jellyfin behaviours we rely on, each tied to its proof

- **Files**: the table above; CircleSyncTask.cs:102-106; CircleCleanup.cs:8-12; design.md Sync bullets; spikes 01/02/04.
- **What hurts on an upgrade**: when the matrix fails on a new tag, nothing maps the failing check to the quirk it guards; one quirk (IsShortcut skips trickplay/chapters) has no check at all, and its failure mode is silent heavy traffic to owners.
- **Candidate deepening**: a short "Jellyfin behaviours relied on" section (design.md or its own doc) listing each quirk, the code that depends on it, and the named integration check; add a matrix check that a Remote title gets no trickplay/chapter images after a scan. Not a code module, but it is the locality an upgrader needs.
- **Dependency category**: true external (Jellyfin behaviour).
- **Payoff**: medium, very cheap.

### 6. One declared Jellyfin version

- **Files**: Jellyfin.Plugin.JellyShare.csproj:15-16; scripts/release.sh:19; .github/workflows/ci.yml:41; tests/integration/env.sh:19; spikes/01-forced-relay/up.sh:6; tests/matrix.sh:9; Contract/12.4.
- **What hurts**: an upgrade edits 6-7 files that nothing ties together (e.g. bumping the package but not `TARGET_ABI` ships a manifest that claims the old ABI). The integration harness's helpers live in a spike folder.
- **Candidate deepening**: declare the Jellyfin version once (e.g. an MSBuild property) and derive the ABI, the default image tag and the contract folder from it; move `spikes/01-forced-relay/setup.py` helpers under tests/integration.
- **Dependency category**: true external (build/release tooling).
- **Payoff**: low-medium, trivial effort.
