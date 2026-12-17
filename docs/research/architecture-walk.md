# Architecture walk — Jelly Share plugin (2026-12-16)

Scope: `src/JellyShare.Core`, `src/Jellyfin.Plugin.JellyShare`, `tests/`. Vocabulary: `.claude/skills/codebase-design/SKILL.md` (module, interface, implementation, depth, seam, adapter, leverage, locality). Domain terms: `GLOSSARY.md`. Decisions in `docs/adr/0001..0004` are taken as given.

Status: done.

## Raw observations (appended while reading)

- `CircleSyncTask.ExecuteAsync` (src/Jellyfin.Plugin.JellyShare/CircleSyncTask.cs:44-106) holds the Sync's real policy: offline fallback via `CatalogCache` (:55-72), cache pruning (:75), the per-folder split of the plan by string prefix (:80-85), the `.strm` content format `{playBase}/JellyShare/Play/{key}` (:84), the `index.json` format (:88-91), library creation (:93, :151-175) and the "scan only if something changed" rule (:100-103). None of it is reachable from `tests/JellyShare.Core.Tests`.
- Folder names "movies"/"shows" are constants in `CirclePlanner` (CirclePlanner.cs:13-14) and baked into `RelativePath` (:62, :79); the task then re-parses `RelativePath` by prefix and strips it (CircleSyncTask.cs:83-84) and re-pairs folder with library name/type (:155-159). The planner's output format is an implicit contract with the task.
- `index.json` is written as `Dictionary<key, IReadOnlyList<Copy>>` with default `JsonSerializer` options (CircleSyncTask.cs:88-91), path `DataFolderPath/index.json` inline. No reader exists yet; step 3's playback endpoint must re-derive path, shape and casing. Note it is not written atomically, unlike `CatalogCache.Save` (CatalogCache.cs:22-24).
- `Plugin.Instance` static access in CircleSyncTask.cs:46 and MembersController.cs:49, :62, :66. Paths (`CircleRoot`, `CacheFolder`, `DataFolderPath`) hang off the plugin singleton (Plugin.cs:32-35).
- `MemberClient` constructed in two places with the same recipe (CircleSyncTask.cs:49, MembersController.cs:38); base-URL normalisation duplicated (CircleSyncTask.cs:108, MembersController.cs:34).
- `CatalogCache.PathFor` borrows `CirclePlanner.Safe` (CatalogCache.cs:51) — the cache depends on the planner only for a path-sanitising helper.
- `OwnTitles` (CircleSyncTask.cs:111-148) maps Jellyfin `BaseItem` to `Title`, parallel to `MemberClient.GetCatalogAsync`'s DTO mapping (MemberClient.cs:58-78). The own-side mapping omits `SeriesYear` (:131-139) and relies on `path.StartsWith(circleRoot)` without a trailing separator (:123).
- Error policy of the Sync lives only in a catch filter (CircleSyncTask.cs:63): any `HttpRequestException` counts as "offline", including the 401 that `EnsureSuccessStatusCode` raises (MemberClient.cs:108-109) when the other Member has **disabled our Circle account**. The revoked Member's titles then stay listed from cache forever, although docs/design.md ("Membership") treats disabling the Circle account as part of removal. Conversely a `JsonException`, the `InvalidOperationException` from an empty body (MemberClient.cs:110-111) or a `UriFormatException` from a bad `BaseUrl` (CircleSyncTask.cs:108) is not caught and aborts the whole Sync for every Member. None of this is covered by a test (the integration test only exercises the happy path, sync_check.py:45-80).
- Copy identity across modules: `Copy.Member` is the Member's display name (Titles.cs:29). The planner sorts Members `Ordinal` (CirclePlanner.cs:76); the controller matches names `OrdinalIgnoreCase` (MembersController.cs:47, :57); the cache file name is `Safe(name).Replace(' ', '_')` (CatalogCache.cs:51), so "a b" and "a_b" (or "AC/DC" and "AC DC") share one cache file. Step 3 must resolve `Copy.Member` back to a `MemberConfig` (base URL, token) by name, which will be a third, unstated matching rule.
- Planner grouping uses only the first key of the first-seen entry (CirclePlanner.cs:32), while `owned` matching uses all keys (:27). By code reading (not executed): a Member whose movie carries only an IMDB id and another whose Copy carries TMDB+IMDB produce two groups (`movie-imdb-…` and `movie-tmdb-…`), hence two `.strm` folders (`[imdbid-…]` and `[tmdbid-…]`, :60-61) for the same title. GLOSSARY ("Remote title … appears once") says otherwise. The same holds for episodes keyed by TVDB on one side and TMDB on the other, and for the series folder map keyed by `provider:id` (:68). The existing test `Same_movie_at_two_members_is_one_remote_title_with_two_copies` (CirclePlannerTests.cs:30-40) only covers the case where the first Member's preferred key is shared.
- Step 4 (external subtitles) collides with `StrmFolder`'s rule "only ever deletes .strm files" (StrmFolder.cs:11, :50-57): a subtitle downloaded next to a `.strm` is never removed when its title leaves the Circle, and its folder is then never empty, so it survives forever (StrmFolderTests.cs:22, :29 pin this as intended). Nobody owns the lifecycle of the non-.strm files of a Remote title.
- Shallow pieces by the deletion test: `TitleKeys.Primary` (TitleKeys.cs:33) is used only by a test (MemberClientTests.cs:51). `Plugin.CircleRoot`/`CacheFolder` (Plugin.cs:32-35) are one-line path joins, but deleting them would scatter the layout; they earn little but cost little. `CatalogCache` is small yet deep enough (atomic save, prune) — deleting it would push file-format and atomicity into the task.
- MemberClient's auth header hard-codes `Version="0.1.0"` (MemberClient.cs:116). Step 3 needs new calls on the same Member (PlaybackInfo, stream) with the same header and token, plus a way to tell "offline/busy" from "refused" for fallback — the same classification the Sync lacks.

## Candidate deepenings

Ordered by expected payoff for delivery step 3 (relayed playback with Copy choice and fallback). No interface signatures are proposed; each candidate says what the module should hide, not how it is called.

### 1. The Sync pass as one deep module in JellyShare.Core

- **Files**: src/Jellyfin.Plugin.JellyShare/CircleSyncTask.cs:44-106, src/JellyShare.Core/CatalogCache.cs, CirclePlanner.cs, StrmFolder.cs, MemberClient.cs:41-82; tests/integration/sync_check.py.
- **Problem**: The pure pieces (`CirclePlanner`, `StrmFolder`, `CatalogCache`) are unit-tested, but the policy that decides what a Sync actually does — which failures mean "offline, use cache", pruning, splitting the plan per Circle library, the `.strm` content, writing the index, "scan only if changed" — sits in `ExecuteAsync` in the plugin assembly with no locality and only a happy-path integration test. The revoked-account and malformed-response cases above are exactly the bugs this shape hides.
- **Solution**: Move the whole pass — read each Member's Catalog with fallback to the cache, plan, write each Circle library folder, write the index, report what changed and which Members were served from cache — into one Core module. It takes the Member list, the own titles, a root folder and a way to read Catalogs. `CircleSyncTask` shrinks to an adapter: map Jellyfin items to own titles, create the libraries, queue the scan when the report says so. `CirclePlanner`, `StrmFolder` and `CatalogCache` become internal to it.
- **Wins**: Locality: the Sync's rules live in one file and one test class. Leverage: the plugin task and any future "Sync now" endpoint call one thing. Tests: offline fallback, revoked account, one bad Member not aborting the others, Member removal, idempotent second Sync and the per-library split become fast unit tests through the new interface; the integration test can stay as a smoke test. Per DEEPENING.md "replace, don't layer", the folder-level `StrmFolderTests` and most `CirclePlannerTests` could later move to this interface.
- **Dependencies**: filesystem is local-substitutable (temp dir, already used in StrmFolderTests.cs:8). Reading other Members' Catalogs is ports & adapters: the HTTP adapter is today's `MemberClient`, the test adapter an in-memory Catalog per Member — two real adapters, so the seam is justified. Jellyfin's `ILibraryManager` (own titles, library creation, scan) is true external and stays in the plugin-side adapter.
- **Strength**: Strong.
- **ADR conflict**: none. Consistent with docs/design.md "Remote titles stay listed when their owner's server is offline"; it also forces an explicit decision on whether a refused Circle account counts as offline.

### 2. The Copy index as a module shared by Sync (writer) and Play (reader)

- **Files**: CircleSyncTask.cs:87-91, Titles.cs:29, Configuration/PluginConfiguration.cs:6-17, MembersController.cs:47, :57; future playback endpoint.
- **Problem**: `index.json`'s path, JSON shape and casing are defined inline by the writer, with no reader yet, and the file is not replaced atomically (unlike CatalogCache.cs:22-24). The Copies in it name Members by display name, and step 3 will have to resolve those names back to base URL and token with a matching rule that already differs between modules (Ordinal vs OrdinalIgnoreCase vs `Safe(...)`).
- **Solution**: One module owns "which Copies exist for a Remote title key": it is written from a plan, read by key, stored atomically, and it answers with Copies already joined to the current Members' connection details, in preference order, dropping Copies of Members removed since the last Sync. The Sync and the playback endpoint both go through it; nobody else knows the file exists.
- **Wins**: Locality: format, atomicity, staleness and Member-name matching are decided once. Leverage: step 3's endpoint starts from "ordered candidates for this key" rather than from a file path. Tests: round-trip, concurrent read during rewrite, removed Member, renamed-case Member — all without Jellyfin.
- **Dependencies**: local-substitutable (filesystem in a temp dir); Member config is in-process data.
- **Strength**: Strong (it is on step 3's critical path).
- **ADR conflict**: none; it implements ADR 0004's "fallback between Copies happens when you press play".

### 3. A Member connection module (deepen MemberClient around a Member, not a URL + token)

- **Files**: src/JellyShare.Core/MemberClient.cs, CircleSyncTask.cs:49, :57, :63, :108, MembersController.cs:34-45, tests/JellyShare.Core.Tests/MemberClientTests.cs.
- **Problem**: Every caller must know to normalise the base URL, pick the HttpClient and device id, pass the token on every call, and interpret raw `HttpRequestException`s; this recipe is duplicated in two places (CircleSyncTask.cs:49/108, MembersController.cs:34/38) and step 3 will add a third with streaming. The distinction the design needs — offline or busy (fall back), refused (account revoked), broken response — is not expressed anywhere.
- **Solution**: Make the module represent "one Member's Home server reached through our Circle account": built from a Member's configuration, it hides URL normalisation, the auth header, paging, and turns transport failures into a small set of domain outcomes (unreachable/busy, refused, ok). Step 3 adds playback-info and stream reads behind the same module, so the relay and the bitrate-cap behaviour (enforced by the owner's Jellyfin, ADR 0003) are reached the same way the Catalog is.
- **Wins**: Leverage: Sync, Members admin and Play share one way to talk to a Member. Locality: auth header (incl. the hard-coded version, MemberClient.cs:116) and error classification in one place. Tests: the existing `FakeServer` handler (MemberClientTests.cs:10-37) keeps testing the HTTP side; candidates 1 and 2 test against an in-memory Member.
- **Dependencies**: ports & adapters — HTTP adapter for production, in-memory adapter for Sync/Play tests. The Jellyfin REST interface of the other Member is effectively true external (we do not control Jellyfin), so the HTTP adapter itself stays tested with a mocked `HttpMessageHandler`.
- **Strength**: Worth exploring now; becomes Strong once step 3 begins.
- **ADR conflict**: none, as long as it only ever uses the Circle account token (ADR 0003: never an admin API key) and the relay stays on the viewer's Home server (ADR 0002).

### 4. One owner for the Circle library layout

- **Files**: CirclePlanner.cs:13-14, :62, :79; CircleSyncTask.cs:17-18, :80-85, :155-159; Plugin.cs:32; CatalogCache.cs:51; future Play route.
- **Problem**: The knowledge "movies go to folder `movies` in library *Circle movies* of type movies; episodes to `shows` / *Circle shows* / tvshows; each `.strm` holds `{PlaybackBaseUrl}/JellyShare/Play/{key}`" is split across the planner (folder prefix baked into `RelativePath`), the task (re-parsing the prefix by string, pairing folder with library name and type, building the URL) and, soon, the playback route attribute. A third library or a URL change has to be made in three places that no test ties together. `CatalogCache` borrowing `CirclePlanner.Safe` is a symptom of the same missing home.
- **Solution**: One module describes the Circle libraries (name, folder, collection type, which title kind goes there) and the `.strm` URL for a key. The planner returns a library plus a path inside it instead of a prefixed string, and the playback route is built from the same definition. This could be absorbed into candidate 1 rather than stand alone.
- **Wins**: Locality for layout changes; removes the string re-parsing at CircleSyncTask.cs:83-84; one test can assert "every planned title lands in a library that gets created".
- **Dependencies**: in-process.
- **Strength**: Worth exploring (small, but cheap and removes a seam leak step 3 would widen).
- **ADR conflict**: none (ADR 0004 requires the URL to carry no secret; centralising the URL makes that easier to check).

### 5. Hide `Plugin.Instance` behind injected settings

- **Files**: CircleSyncTask.cs:46-48, MembersController.cs:49, :62, :66, Plugin.cs:15, :23, :32-35.
- **Problem**: The task and the controller reach configuration, paths and persistence through a static singleton, so neither can be exercised without a loaded Jellyfin plugin, and the future playback endpoint will add a third such reader.
- **Solution**: Let the plugin hand its settings and paths to the modules that need them (via Jellyfin's plugin service registration), so the Core modules from candidates 1–3 receive values, not the plugin. Only the plugin-side adapters still know about `Plugin`.
- **Wins**: Mostly testability of the controller and endpoint; small locality gain. Most of the value is already captured if candidates 1–3 move logic into Core and take plain values.
- **Dependencies**: Jellyfin host is true external (mock); the settings themselves are in-process.
- **Strength**: Speculative — `Plugin.Instance` is the idiomatic Jellyfin pattern, and after candidates 1–3 the plugin assembly would be thin adapters where this matters little.
- **ADR conflict**: none.

## Not candidates (checked and left alone)

- `TitleKeys` / `Titles` records: small and pure; `TitleKeys` is deep enough (provider precedence, normalisation). Only `TitleKeys.Primary` (TitleKeys.cs:33) fails the deletion test (test-only caller). The planner grouping issue (CirclePlanner.cs:32) is a correctness fix inside the planner, not a reshaping; it would be easiest to pin with a test once candidate 1 exists, or directly in CirclePlannerTests now.
- `StrmFolder`: deep for its size (path-escape guard, idempotence, empty-folder cleanup). The step-4 subtitle lifecycle gap should be settled inside it (or inside candidate 1), not by a new module.
