# Jellyfin API & extensibility capabilities (for friend catalog sharing)

Status: COMPLETE
Date: 2026-12-16. Target versions: Jellyfin 10.10.x / 10.11.x.

Question: what does Jellyfin technically allow that a "friend catalog sharing" tool (each friend runs their own server, no file copies, friends browse and maybe stream each other's catalogs) could build on?

Source-version note: `master` is already the 13.0 development line (`VersionPrefix 13.0.0`, net10.0). Key security/auth facts below were cross-checked on branch `release-12.z` (VersionPrefix 12.4.0): `EnableLegacyAuthorization` exists in `ServerConfiguration.cs`, and `VideosController` `{itemId}/stream` has no `[Authorize]` attribute there too.

Sources legend: [docs] = jellyfin.org docs, [api] = api.jellyfin.org OpenAPI, [src] = github.com/jellyfin/jellyfin source path, [tmpl] = jellyfin-plugin-template.

## 0. Version landscape (important correction to the brief)

- The brief assumed "10.10.x / 10.11.x" is current. As of 2026-12 the current stable line is **Jellyfin 12.x**: `v12.0` was published 2026-09-08, latest is `v12.4` (2026-10-26). Source: GitHub releases API `https://api.github.com/repos/jellyfin/jellyfin/releases` and release notes `https://github.com/jellyfin/jellyfin/releases/tag/v12.0`. The project jumped from 10.11 to 12.0 (no 11).
- Direct upgrades from 10.10.7 / 10.11.x to 12.0 are supported. Friends may therefore run a mix of 10.10, 10.11 and 12.x for a while; our tool should target the API surface common to 10.10.7+ and 12.x.
- 12.0 breaking changes relevant to us (from the v12.0 release notes):
  - Legacy route prefixes `/emby/*` and `/mediabrowser/*` removed.
  - **"Legacy authorization" disabled by default** (and migrated off on existing installs) -> see Auth section: `X-Emby-Token`, `X-MediaBrowser-Token`, `X-Emby-Authorization`, `api_key` query param, and `Emby` as auth scheme name are only accepted when `EnableLegacyAuthorization=true`.
  - `GET /QuickConnect/Initiate` removed (the `POST` variant remains).
  - Plugins must be re-validated against 12.0 (database changes: relational `LinkedChildren`, etc.) -> any server-side plugin we ship must be built per server ABI (10.10 vs 10.11 vs 12.x).
  - New in 12.0: plugin-extensible **search providers** and **similarity/recommendation providers**; "Allow tmdb, tvdb, and imdb as aliases for the tmdbid, tvdbid, imdbid provider IDs"; parental filtering enforced on more endpoints.

## 1. Authentication

### 1.1 Authorization header format
- Canonical header: `Authorization: MediaBrowser Client="jelly-share", Device="server-a", DeviceId="...", Version="0.1.0", Token="<token>"`.
  Parsed in [src] `Jellyfin.Server.Implementations/Security/AuthorizationContext.cs` (`GetAuthorizationInfoFromDictionary`, `GetAuthorizationDictionary`): keys `DeviceId`, `Device`, `Client`, `Version`, `Token`; scheme name must be `MediaBrowser` (`Emby` only accepted with legacy auth enabled).
- Token lookup order (same file, master / 12.x):
  1. `Token=` inside the `Authorization` header;
  2. `X-Emby-Token` header (legacy only);
  3. `X-MediaBrowser-Token` header (legacy only);
  4. **`ApiKey` query string parameter (always accepted)**;
  5. `api_key` query string parameter (legacy only).
  Consequence: on 12.x, URLs must use `?ApiKey=<token>` (capital A/K), not `?api_key=`. On 10.10/10.11, `api_key` still works (legacy was on by default there). Use `ApiKey` everywhere for forward compatibility.
- The token can be **either** a user session access token or an admin-created API key: the context first looks up a device/session with that `AccessToken`; if none, it looks in the `ApiKeys` table and sets `IsApiKey=true`.

### 1.2 API keys (admin-created)
- Created in Dashboard -> API Keys, or `POST /Auth/Keys?app=<name>` (admin only), listed `GET /Auth/Keys`, revoked `DELETE /Auth/Keys/{key}`. [src] `Jellyfin.Api/Controllers/ApiKeyController.cs`; docs: https://jellyfin.org/docs/general/server/settings (API keys) and https://api.jellyfin.org.
- **API keys are NOT scoped**: [src] `Jellyfin.Api/Auth/CustomAuthenticationHandler.cs` grants `role = UserRoles.Administrator` when `authorizationInfo.IsApiKey` is true. An API key is effectively full-admin, not tied to a user (UserId is empty). Never hand an API key to a friend.
- Because an API key has no user, user-scoped endpoints (`/Users/{id}/Items`, `/UserItems/...`, Resume, user data) need an explicit `userId` parameter; library permission filtering then applies for that `userId`.

### 1.3 User access tokens
- `POST /Users/AuthenticateByName` with `{"Username":..., "Pw":...}` plus the `Authorization: MediaBrowser Client=..., Device=..., DeviceId=..., Version=...` header (no token) returns `AuthenticationResult { User, SessionInfo, AccessToken, ServerId }`. The `AccessToken` is bound to that (DeviceId, user) pair and appears as a device in Dashboard -> Devices; it is revocable via `DELETE /Devices?id=` or `POST /Sessions/Logout`.
- **Scoping a non-admin token**: there is no OAuth-style scope mechanism. A user token's power is exactly the user's `UserPolicy` (see section 2). So "scoping" = creating a dedicated, restricted Jellyfin user (e.g. `friend-alice`) whose policy limits folders, bitrate, downloads, etc. Tokens do not expire on their own (they live until logout/device deletion).
- Note the `UserPolicy.EnabledDevices / EnableAllDevices` fields allow pinning a user to specific device IDs.

### 1.4 Quick Connect
- [src] `Jellyfin.Api/Controllers/QuickConnectController.cs`: `GET /QuickConnect/Enabled`, `POST /QuickConnect/Initiate` (unauthenticated client gets `Code` + `Secret`), `GET /QuickConnect/Connect?secret=` (poll), `POST /QuickConnect/Authorize?code=&userId=` (requires an already-authenticated user; admins can authorize for another `userId`), then `POST /Users/AuthenticateWithQuickConnect {"Secret":...}` returns a normal `AuthenticationResult` with an access token.
- Useful for our tool: an aggregator/companion can obtain a **user token without ever seeing the password** — the friend's server admin (or the friend-account user) types a 6-character code. Must be enabled server-side (Dashboard -> General -> Quick Connect). `GET /QuickConnect/Initiate` was removed in 12.0; use `POST`.
- Docs: https://jellyfin.org/docs/general/server/quick-connect

### 1.5 SSO / external identity
- Authentication is pluggable via `IAuthenticationProvider` / `IPasswordResetProvider` (`UserPolicy.AuthenticationProviderId`, `PasswordResetProviderId`).
- Official LDAP plugin: https://github.com/jellyfin/jellyfin-plugin-ldapauth (in the official repo).
- Third-party SSO plugin (OIDC + SAML): https://github.com/9p4/jellyfin-plugin-sso — adds `/sso/OID/start/{provider}` and `/sso/OID/redirect/{provider}` endpoints, auto-creates users, maps roles/groups to admin and library folders; it is community-maintained and does not work in all native clients (web flow, then token injected). It has historically lagged server major versions — check compatibility with 12.x.
- No built-in federation: there is no concept of a "remote user" from another Jellyfin server. Cross-server identity would have to be layered on top (e.g. a shared OIDC provider run by the friend group, or our own token broker).

## 2. User model & permissions (`UserPolicy`)

[src] `MediaBrowser.Model/Users/UserPolicy.cs`; set via `POST /Users/{userId}/Policy` (admin). Create users with `POST /Users/New` (admin). Docs: https://jellyfin.org/docs/general/server/users/

| Need | UserPolicy field(s) | Notes |
|---|---|---|
| Per-library access | `EnableAllFolders`, `EnabledFolders: Guid[]`, `BlockedMediaFolders` | Folder GUIDs = library (CollectionFolder) IDs from `GET /Library/VirtualFolders` (`ItemId`) or `/Library/MediaFolders`. Enforced on all item queries for that user. |
| Channels access | `EnableAllChannels`, `EnabledChannels`, `BlockedChannels` | Relevant if we inject content via a channel plugin. |
| Parental ratings | `MaxParentalRating`, `MaxParentalSubRating` (sub-rating is a recent addition; present on master/12.x), `BlockUnratedItems: UnratedItem[]` | 12.0 "fixes to the parental rating system" and enforcement on more endpoints. |
| Tags | `BlockedTags`, `AllowedTags` | `AllowedTags` = whitelist: only items carrying one of the tags are visible (recent versions; verify on 10.10). Lets an owner share a hand-picked subset by tagging items (e.g. tag `share-friends`) without a separate library. |
| Remote access | `EnableRemoteAccess` | If false, user can only connect from LAN subnets (`LocalNetworkSubnets`). Friends connecting over the Internet/VPN may be classified as remote depending on source IP. |
| Max bitrate | `RemoteClientBitrateLimit` (bps, 0 = unlimited) | Applies to remote clients only; server-wide `RemoteClientBitrateLimit` also exists in `ServerConfiguration`. |
| Simultaneous sessions | `MaxActiveSessions` (0 = unlimited) | Limits concurrent logged-in sessions/devices, not strictly concurrent streams. No per-user "max concurrent streams" field. |
| Transcoding | `EnableMediaPlayback`, `EnableAudioPlaybackTranscoding`, `EnableVideoPlaybackTranscoding`, `EnablePlaybackRemuxing`, `ForceRemoteSourceTranscoding` | Disabling video transcoding protects the owner's CPU/GPU: friend can only direct play/remux. |
| Download | `EnableContentDownloading`, `EnableSyncTranscoding`, `EnableMediaConversion` | `EnableContentDownloading=false` blocks `GET /Items/{id}/Download` (but anyone who can direct-stream can technically save the bytes). |
| Deletion / management | `EnableContentDeletion`, `EnableContentDeletionFromFolders`, `EnableCollectionManagement`, `EnableSubtitleManagement`, `EnableLyricManagement` | Keep all false for friend accounts. |
| Misc | `IsHidden` (hide from login screen), `IsDisabled`, `AccessSchedules`, `LoginAttemptsBeforeLockout`, `EnableUserPreferenceAccess`, `EnableRemoteControlOfOtherUsers`, `EnableSharedDeviceControl`, `EnablePublicSharing`, `SyncPlayAccess`, `EnableLiveTvAccess/Management` | `IsHidden=true` keeps friend accounts off the public login picker. |

Takeaway: Jellyfin's user model is rich enough to implement "Plex-style share with friend X: libraries A,B, max 8 Mbps, no transcoding, no download" as **a dedicated local user per friend on the owner's server**. That is the one native mechanism for cross-person access control.

## 3. Catalog APIs

All routes verified in [src] `Jellyfin.Api/Controllers/ItemsController.cs` and `LibraryController.cs` (master = 12.x). Interactive reference: https://api.jellyfin.org (OpenAPI JSON per version at `https://api.jellyfin.org/openapi/jellyfin-openapi-stable.json`; every server also serves its own spec at `/api-docs/openapi.json` and Swagger UI at `/api-docs/swagger`).

### 3.1 Listing items
- `GET /Items?userId=...` (preferred, 10.9+) and legacy `GET /Users/{userId}/Items` (still present). With a user token the `userId` is implied; with an API key it must be passed explicitly. Results are filtered by that user's `UserPolicy` (folders, parental, tags).
- Useful query parameters (extracted from `GetItems` signature): `parentId` (library/folder), `recursive`, `includeItemTypes` / `excludeItemTypes` (`Movie,Series,Season,Episode,BoxSet,MusicAlbum,Audio,...`), `mediaTypes`, `fields` (opt-in extra fields: `ProviderIds, Overview, Genres, People, MediaStreams, MediaSources, DateCreated, Path, ParentId, PrimaryImageAspectRatio, SortName, Studios, Taglines, ...`), `sortBy` (`DateCreated, SortName, PremiereDate, ProductionYear, CommunityRating, Random, ...`) + `sortOrder`, `searchTerm`, `genres`, `years`, `tags`, `officialRatings`, `isHd`, `videoTypes`, `hasImdbId` / `hasTmdbId` / `hasTvdbId`, `minPremiereDate` / `maxPremiereDate`, **`minDateLastSaved`**, **`minDateLastSavedForUser`**, `isPlayed`, `isFavorite`, `ids`, `excludeItemIds`, `nameStartsWith`, `audioLanguages` / `subtitleLanguages` (new in 12.0), `enableUserData`, `enableImageTypes`, `imageTypeLimit`, `enableTotalRecordCount`, `collapseBoxSetItems`, `locationTypes`, `isMissing`.
- **Pagination**: `startIndex` + `limit`; response is `BaseItemDtoQueryResult { Items[], TotalRecordCount, StartIndex }`. Set `enableTotalRecordCount=false` on big libraries for speed.
- Library discovery: `GET /UserViews?userId=` (the user's top-level views), `GET /Library/MediaFolders` (admin), `GET /Library/VirtualFolders` (admin; returns `ItemId`, `CollectionType`, `Locations`). `GET /Items/Counts` gives per-type counts.
- Single item: `GET /Items/{itemId}?userId=` (10.9+ form; legacy `GET /Users/{userId}/Items/{itemId}`). TV: `GET /Shows/{seriesId}/Seasons`, `GET /Shows/{seriesId}/Episodes`.
- Note: there is **no public query parameter to look items up by provider ID** (e.g. "give me the item with tmdb=603") in the `/Items` signature; `hasTmdbId` only tests presence. Cross-server matching must be done client-side after pulling `fields=ProviderIds`.

### 3.2 Provider IDs (for de-duplication across servers)
- `BaseItemDto.ProviderIds` is a `Dictionary<string,string>`, returned when `fields=ProviderIds` is requested. Typical keys: `Tmdb`, `Imdb`, `Tvdb`, `TmdbCollection`, `Zap2It`, `MusicBrainz*`, `AudioDb*` (keys from `MediaBrowser.Model/Entities/MetadataProvider.cs`).
- Coverage depends on each server's metadata fetchers: movies almost always have `Tmdb` + `Imdb`; series typically `Tvdb` + `Tmdb` + `Imdb`; episodes usually `Tvdb`/`Tmdb`/`Imdb` when matched. Unmatched/home videos have none. 12.0 adds parsing IDs from folder names (`[tmdbid-603]`, now also `[tmdb-603]`), TVDB IDs for movies, and IDs from season/episode folder names.
- Recommended dedup key: `Imdb` -> else `Tmdb` (+type) -> else `Tvdb` -> else normalized `Name + ProductionYear`. For episodes: series key + `ParentIndexNumber` (season) + `IndexNumber` (episode).
- Item `Id`s are server-local GUIDs (derived from path), never stable across servers.

### 3.3 Images
- `GET /Items/{itemId}/Images/{imageType}[/{imageIndex}]` with `maxWidth`, `maxHeight`, `fillWidth`, `fillHeight`, `quality`, `format` (`Webp`, `Jpg`, ...), `tag` (cache-buster from `ImageTags`). Image types: `Primary, Backdrop, Thumb, Logo, Banner, Art, Disc, Screenshot, Chapter`.
- [src] `Jellyfin.Api/Controllers/ImageController.cs`: the GET image routes carry **no `[Authorize]` attribute** -> images are fetchable anonymously if you know the item GUID. Practical: an aggregator can hot-link or cache posters cheaply. 12.0: no upscaling beyond source resolution.
- Since provider IDs are present, an aggregator can alternatively fetch artwork from TMDB directly and avoid hitting friends' servers.

### 3.4 Change detection
- Polling: `GET /Items?recursive=true&minDateLastSaved=<ISO8601>&fields=ProviderIds,DateCreated` (items whose DB row changed since T), or sort by `DateCreated` desc for "recently added". `GET /Items/Latest?userId=&parentId=` returns recently added grouped items.
- Deletions are not visible via polling deltas (deleted rows simply disappear) -> periodic full ID-set reconciliation is needed, or use events.
- WebSocket push: connect to `ws(s)://server/socket?ApiKey=<token>&deviceId=<id>` ([src] `Jellyfin.Api/WebSocketListeners/*`, `Emby.Server.Implementations/HttpServer/WebSocketManager.cs`). The server sends `MessageType: "LibraryChanged"` with `Data: { ItemsAdded[], ItemsUpdated[], ItemsRemoved[], FoldersAddedTo[], FoldersRemovedFrom[], CollectionFolders[] }` ([src] `Emby.Server.Implementations/EntryPoints/LibraryChangedNotifier.cs`). Notifications are debounced by `ServerConfiguration.LibraryUpdateDuration` seconds and **filtered per user** (`TranslatePhysicalItemToUserLibrary(i, user)`), so a friend account only hears about items it can see. Also useful: `UserDataChanged`, `Sessions`, `KeepAlive` (client must send `KeepAlive` messages).
- Server-side (plugin): `ILibraryManager.ItemAdded / ItemUpdated / ItemRemoved` events ([src] `MediaBrowser.Controller/Library/ILibraryManager.cs`) — a plugin can push exact deltas (including deletions) to peers or an aggregator.
- Webhook plugin (official repo, https://github.com/jellyfin/jellyfin-plugin-webhook) can POST on `ItemAdded`, playback events, etc. — a zero-code way to notify an aggregator of additions (no generic "ItemRemoved" coverage historically; verify).

## 4. Streaming

### 4.1 Endpoints
- `GET|POST /Items/{itemId}/PlaybackInfo` ([src] `Jellyfin.Api/Controllers/MediaInfoController.cs`): client posts a `DeviceProfile` + `maxStreamingBitrate`; server returns `MediaSources[]` each flagged `SupportsDirectPlay / SupportsDirectStream / SupportsTranscoding`, plus `TranscodingUrl` when needed and a `PlaySessionId`. The decision honours the user's policy (`EnableVideoPlaybackTranscoding`, `RemoteClientBitrateLimit`, etc.).
- Progressive: `GET|HEAD /Videos/{itemId}/stream` and `/Videos/{itemId}/stream.{container}` ([src] `Jellyfin.Api/Controllers/VideosController.cs`). `?static=true&mediaSourceId=...` = raw file bytes with HTTP Range support (true direct stream, zero CPU on the owner's side). Without `static`, parameters drive remux/transcode. Audio: `/Audio/{itemId}/stream`, `/Audio/{itemId}/universal`.
- HLS: `GET /Videos/{itemId}/master.m3u8`, `main.m3u8`, `live.m3u8`, segments `/Videos/{itemId}/hls1/{playlistId}/{segmentId}.{container}` ([src] `Jellyfin.Api/Controllers/DynamicHlsController.cs`, class-level `[Authorize]`). Segment URLs in the playlist carry the auth query param so plain HLS players work.
- Download: `GET /Items/{itemId}/Download` (policy `Download` -> requires `EnableContentDownloading`).
- Report playback: see section 6.

### 4.2 Auth on stream URLs
- Any endpoint accepts the token as `?ApiKey=<token>` (always) or `?api_key=` (only with legacy auth: default on 10.10/10.11, off on 12.x). So stream URLs can be self-contained and handed to a dumb player (VLC, mpv, `<video>`).
- **Security caveat**: in current source `VideosController.GetVideoStream` has **no `[Authorize]` attribute** and the app has no fallback policy ([src] `Jellyfin.Server/Extensions/ApiServiceCollectionExtensions.cs` only sets `DefaultPolicy`). The progressive `/Videos/{id}/stream` route is therefore reachable without a token if the item GUID is known (long-standing known issue, tracked e.g. in jellyfin/jellyfin#1501 "Video streams completely unauthenticated"; see also https://forum.jellyfin.org/t-possible-security-issue). Item GUIDs are derived from file paths, so they are guessable in theory. Our design must not rely on Jellyfin to keep stream URLs secret from the Internet — put the server behind a VPN/overlay or an auth-enforcing reverse proxy if friends' servers are exposed.

### 4.3 Proxying
- Stream URLs are plain HTTP(S) with Range requests / HLS; they can be reverse-proxied (nginx/Caddy/Traefik) and relayed. Docs: https://jellyfin.org/docs/general/post-install/networking/reverse-proxy/ . Requirements: pass `Host`, `X-Forwarded-For`, `X-Forwarded-Proto`; enable WebSocket upgrade on `/socket`; disable buffering for large bodies.
- Jellyfin itself will act as a proxy for remote `Http` media sources: in `VideosController.GetVideoStream`, `if (static && state.InputProtocol == MediaProtocol.Http)` it calls `FileStreamResponseHelpers.GetStaticRemoteStreamResult(state, httpClient, HttpContext)`, i.e. server-side relay of the remote URL; for transcode/remux, ffmpeg reads the remote URL as input. This is the mechanism that makes "server A exposes server B's item" possible (see 5.3).
- Clients can also direct-play a remote URL themselves: jellyfin-web `playbackmanager.js#supportsDirectPlay` plays `mediaSource.Path` directly when `Protocol === 'Http'`, `SupportsDirectPlay` and no `RequiredHttpHeaders` (and `IsRemote` sources are treated as always reachable). Implication: if a remote URL embeds a friend-server token, the end client sees it.

## 5. Server-side plugin system

### 5.1 What a plugin is
- A .NET class library targeting the server's runtime: **net8.0 for 10.10.x, net9.0 for 10.11.x, net10.0 for 12.x** (verified from `MediaBrowser.Controller.csproj` on branches `release-10.10.z`, `release-10.11.z`, `release-12.z`) referencing NuGet `Jellyfin.Controller` / `Jellyfin.Model` **of the exact server version line**, else the plugin shows as `NotSupported`. Template: https://github.com/jellyfin/jellyfin-plugin-template (README pins 10.11.x packages). Docs: https://jellyfin.org/docs/general/server/plugins/ .
- Distributed as a DLL in `<data>/plugins/<Name>_<version>/` or through a custom **plugin repository manifest** (JSON URL added in Dashboard -> Plugins -> Repositories). One build per ABI line (10.10, 10.11, 12.x); 12.0 release notes explicitly tell users to remove third-party plugins before migrating.
- License: plugins link GPLv3 Jellyfin packages -> must be GPLv3-compatible (template README).
- Runs in-process with full server privileges (no sandbox): it can call any internal service (`ILibraryManager`, `IUserManager`, `ISessionManager`, `IMediaSourceManager`, `IDtoService`, `INetworkManager`, `IHttpClientFactory`, ...).

### 5.2 Extension points (verified)
- **Custom REST endpoints**: any `ControllerBase` in the plugin assembly is registered — [src] `Jellyfin.Server/Extensions/ApiServiceCollectionExtensions.cs` does `mvcBuilder.AddApplicationPart(pluginAssembly)` for each plugin. Controllers can use Jellyfin's auth policies (`[Authorize]`, `[Authorize(Policy = Policies.RequiresElevation)]`) or `[AllowAnonymous]` with their own auth (e.g. a peer-to-peer shared secret).
- **DI registration**: `IPluginServiceRegistrator.RegisterServices(IServiceCollection, IServerApplicationHost)`; `IHostedService` background services (cannot be the main plugin class).
- **Scheduled tasks**: `IScheduledTask` (discovered via `GetExports<IScheduledTask>` in [src] `Emby.Server.Implementations/ApplicationHost.cs`), visible/triggerable in Dashboard -> Scheduled Tasks.
- **Library events**: subscribe to `ILibraryManager.ItemAdded / ItemUpdated / ItemRemoved`; `ILibraryPostScanTask` runs after each scan. Also session/playback events via `ISessionManager` (`PlaybackStart`, `PlaybackProgress`, `PlaybackStopped`).
- **Library pipeline**: `IItemResolver`, `IResolverIgnoreRule`, `IMetadataProvider`, `IImageProvider`, `IExternalId`, `IExternalUrlProvider`, `IMetadataSaver`, `IIntroProvider`, `IBaseItemComparer`.
- **Media sources**: `IMediaSourceProvider` (`GetMediaSources(BaseItem)`, `OpenMediaSource(openToken, ...)`) registered via `IMediaSourceManager.AddParts(GetExports<IMediaSourceProvider>())` — a plugin can attach **additional playable sources to any existing item** (e.g. "Version: from Bob's server" on a local movie), with `Protocol=Http`, `Path=<remote URL>`, `IsRemote=true`, optional `RequiresOpening` + `OpenToken` for just-in-time URL minting.
- **New in 12.x**: `ISearchProvider` (extend/replace search results) and `ISimilarItemsProvider` — a plugin could surface friend-catalog hits inside native search on 12.x.
- **Auth**: `IAuthenticationProvider`, `IPasswordResetProvider` (how LDAP/SSO plugins work).
- **Config UI**: `IHasWebPages` / `PluginPageInfo` embedded HTML+JS pages in the dashboard.

### 5.3 Channels (`IChannel`)
- Interface: [src] `MediaBrowser.Controller/Channels/IChannel.cs` — `Name`, `Description`, `DataVersion`, `HomePageUrl`, `ParentalRating`, `GetChannelFeatures()`, `IsEnabledFor(userId)`, `GetChannelItems(InternalChannelItemQuery)`, `GetChannelImage`, `GetSupportedChannelImages`. Optional: `IRequiresMediaInfoCallback.GetChannelItemMediaInfo(id)` (resolve stream URL lazily at play time), `ISupportsLatestMedia`, `ISearchableChannel`, `IHasFolderAttributes`, `ISupportsMediaProbe`, `IDisableMediaSourceDisplay`, `IHasCacheKey`, `ISupportsDelete`.
- Channels are injected through DI (`IEnumerable<IChannel>` in [src] `src/Jellyfin.LiveTv/Channels/ChannelManager.cs`), so a plugin registers one via `IPluginServiceRegistrator`.
- `ChannelItemInfo` ([src] `MediaBrowser.Controller/Channels/ChannelItemInfo.cs`) carries `Name, Overview, Genres, Studios, Tags, People, CommunityRating, RunTimeTicks, ImageUrl, ProviderIds, PremiereDate, ProductionYear, IndexNumber, ParentIndexNumber, SeriesName, OfficialRating, Type (Media|Folder), FolderType, ContentType, MediaSources: List<MediaSourceInfo>, Etag, DateCreated`.
- **Yes, a channel can expose remote content**: items with `MediaSources = [{ Protocol = Http, Path = "https://friend/Videos/{id}/stream?static=true&ApiKey=...", IsRemote = true, SupportsDirectPlay/DirectStream/Transcoding, RequiredHttpHeaders }]`. Clients then either direct-play the URL (web client logic, 4.3) or the local server relays/transcodes it.
- **Limits** (from source + community experience):
  - Channel content lives under the **"Channels" area**, not inside the native Movies/Shows libraries; it does not merge into Home "Continue Watching"/"Next Up" the way library items do, has weaker filtering/sorting, and channel support varies across clients (web/Android fine; some TV/3rd-party clients partial). The Xtream library plugin explicitly moved from channels to native library items for this reason (https://github.com/firestaerter3/Jellyfin-Xtream-Library).
  - Channel results are cached (`CacheLength = 3h` in `ChannelManager.cs`), refresh-driven (`DataVersion`, `Etag`, `AutoRefreshLevels`); not suited to huge catalogs browsed via deep folder trees unless paged (`MaxPageSize`).
  - Access control per user only via `EnableAllChannels/EnabledChannels` and `IsEnabledFor(userId)`.
  - Parental filtering relies on what the channel reports.
- **Alternative: virtual library via `.strm` files**: a `.strm` is a text file containing a URL; placed in a normal library it becomes a **first-class Movie/Episode** (full metadata, Continue Watching, all clients) whose media source is `Protocol=Http`. Known caveats: Jellyfin does **not probe .strm targets during scans** (codec/stream info appears only after first playback; [forum] https://forum.jellyfin.org/t-having-some-trouble-with-strm-files), thousands of files must be written to disk (feature request for DB-backed external streams: https://features.jellyfin.org/posts/4117/), and the URL (with any embedded token) is stored in plaintext and may be handed to clients. Existing projects using this pattern: Gelato (Stremio catalogs as virtual libraries), Jellyfin-Xtream-Library, jf-resolve (https://github.com/vicking20/jf-resolve).
  - A refinement: `.strm` points to **our own plugin endpoint on the local server** (e.g. `http://localhost:8096/JellyShare/Play/{peer}/{remoteId}`) which then redirects/proxies to the friend's server with a fresh token — keeps friend tokens out of files and clients. Combined with `IMediaSourceProvider` this can also be done without `.strm` files, by attaching remote media sources to placeholder items.

## 6. Playback reporting, watched state, SyncPlay

- Reporting ([src] `Jellyfin.Api/Controllers/PlaystateController.cs`): `POST /Sessions/Playing` (start), `/Sessions/Playing/Progress`, `/Sessions/Playing/Ping`, `/Sessions/Playing/Stopped` with `PlaybackStartInfo`/`PlaybackProgressInfo` (`ItemId`, `MediaSourceId`, `PlaySessionId`, `PositionTicks`, `IsPaused`, ...). These update the owner server's "now playing" dashboard, resume points, and fire `ISessionManager` events (webhooks, playback-reporting plugin).
- Watched state: `POST /UserPlayedItems/{itemId}` / `DELETE` (10.9+; legacy `/Users/{userId}/PlayedItems/{itemId}`), `GET|POST /UserItems/{itemId}/UserData` (`Played`, `PlaybackPositionTicks`, `PlayCount`, `IsFavorite`, `LastPlayedDate`). Filters `isPlayed`, `minDateLastSavedForUser` allow syncing.
- Watched state is **per (server, user, item)**. If friend Alice watches Bob's movie via a `friend-alice` account on Bob's server, the state lives on Bob's server; mirroring it into Alice's own server needs our tool (match by provider IDs and call `/UserPlayedItems` on Alice's server). Existing analogues: Trakt plugin, community "watched state sync" scripts.
- **SyncPlay** (`/SyncPlay/*`, `SyncPlayAccess` policy): groups are in-memory on a single server; all participants must be sessions on the same server. No cross-server SyncPlay. Workaround: friends join SyncPlay on the hosting friend's server with their friend account.

## 7. Networking configuration

[src] `MediaBrowser.Common/Net/NetworkConfiguration.cs` (`network.xml`); docs https://jellyfin.org/docs/general/post-install/networking/ and https://jellyfin.org/docs/general/post-install/networking/reverse-proxy/

- `BaseUrl` (e.g. `/jellyfin`) — serve under a sub-path; all API routes shift accordingly. Our client must store full base URLs per peer.
- `KnownProxies` — IPs/hostnames of reverse proxies whose `X-Forwarded-For` is trusted. Without it, every proxied request appears to come from the proxy IP (often LAN), which **breaks the local/remote distinction** (`EnableRemoteAccess`, `RemoteClientBitrateLimit` would treat friends as local!). Must be set correctly if friends arrive via a proxy/tunnel.
- `LocalNetworkSubnets`, `LocalNetworkAddresses`, `IgnoreVirtualInterfaces`, `VirtualInterfaceNames` — define what is "LAN". Important with overlay VPNs (Tailscale `100.64.0.0/10`, WireGuard): if the overlay subnet is listed as local, friends become "local" and bypass remote bitrate limits.
- `EnableRemoteAccess` (server-wide), `RemoteIPFilter` + `IsRemoteIPFilterBlacklist` — server-level IP allow/deny list; useful to only allow the friends' overlay IPs.
- `PublishedServerUriBySubnet` (entries like `192.168.1.0/24=http://192.168.1.10:8096`, `all=https://jf.example.com`, `external=...`) and `EnablePublishedServerUriByRequest` — control the URL the server advertises (in `/System/Info`, auto-discovery, and some generated URLs) to clients from each subnet.
- Ports: `InternalHttpPort` (8096), `InternalHttpsPort` (8920), `PublicHttpPort`, `PublicHttpsPort`, `EnableHttps`, `RequireHttps`, `CertificatePath`; `EnableUPnP` (field still present in `NetworkConfiguration.cs`; UPnP port mapping is unreliable and should not be relied on), `AutoDiscovery` (UDP 7359, LAN only).
- No built-in relay, NAT traversal, or Plex-like "remote access via relay" service: Jellyfin has no central account/discovery service at all. Reachability between friends must come from port-forwarding, a reverse proxy/tunnel (Cloudflare Tunnel — ToS issues for video), or an overlay VPN.
- Server identity: `GET /System/Info/Public` (anonymous) returns `ServerName`, `Id` (stable server GUID), `Version`, `LocalAddress`, `StartupWizardCompleted` — usable for peer identification/version negotiation.

## 8. Key takeaways for our design

Hard facts that constrain every option:
1. **No native federation.** Jellyfin has no remote-user, remote-library, or central account/relay concept. Everything cross-server is ours to build.
2. **API keys are full admin** (`CustomAuthenticationHandler`: `IsApiKey -> Administrator`). They must never leave the owner's machine. The only scopable credential is a **user access token of a dedicated restricted user**, whose `UserPolicy` (folders, `AllowedTags`, bitrate, transcoding, download, sessions, `IsHidden`) gives Plex-like per-friend sharing controls natively.
3. **Catalog sync is cheap**: `/Items` with `fields=ProviderIds`, paging, `minDateLastSaved` deltas, per-user-filtered `LibraryChanged` WebSocket events, and anonymous image GETs. Dedup across servers by IMDB/TMDB/TVDB IDs (item GUIDs are server-local).
4. **Streaming works with self-contained URLs** (`?ApiKey=` on all versions; `api_key` only with legacy auth, off by default on 12.x), is plain HTTP/HLS and proxyable. Jellyfin can relay or transcode a remote `Http` media source itself.
5. **Security**: `/Videos/{id}/stream` is unauthenticated in current source (10.x through 12.x). Never expose a friend server directly to the Internet just for this feature; prefer an overlay network / authenticating proxy.
6. **Version skew**: friends will run 10.10 (net8), 10.11 (net9) and 12.x (net10). Pure-HTTP integrations work across all; server plugins need one build per line and re-testing at each major.

### Approach A — Provision friend accounts on each other's servers (+ thin companion app)
Each owner's server gets a hidden, restricted user per friend (`POST /Users/New` + `POST /Users/{id}/Policy`), created by our tool with the owner's admin rights. Friends add the server in their normal Jellyfin clients (multi-server clients: web, Android, Findroid, Swiftfin, Infuse/Streamyfin) or our companion app aggregates. Tokens can be obtained via Quick Connect without sharing passwords.
- Pros: 100% native — access control, transcoding, playback reporting, resume, SyncPlay (on the host's server), parental controls all just work; no plugin ABI to maintain; works on 10.10–12.x.
- Cons: no unified catalog — friends see N separate servers in clients (most clients handle multi-server poorly); every server must be reachable by every friend (networking burden); watched state is split per server; user-management sprawl (N×(N-1) accounts) unless automated; owners must trust friends with an account (mitigated by policy).

### Approach B — External aggregator web app (federated index + stream broker)
A small service per friend group (or per friend) holds friend-account tokens for each server, indexes catalogs (`/Items` + provider IDs, delta via `minDateLastSaved` / `LibraryChanged`), dedups, and offers a unified "who has what" UI. Playback either redirects to the owning server's web UI / deep link, or hands the browser/player a signed `master.m3u8` / `stream?static=true` URL (optionally proxied through the aggregator).
- Pros: unified, deduplicated catalog ("3 friends have Dune, best quality: Bob's 4K"); independent of Jellyfin plugin ABI; can add request/wishlist features; zero install on friends' servers beyond a friend account.
- Cons: not visible inside native Jellyfin clients (TV apps) — a separate UI; if it proxies streams it pays bandwidth; holding tokens for all servers is a sensitive central point; playback reporting/resume must be forwarded explicitly (`/Sessions/Playing*`) to keep owners' dashboards accurate.

### Approach C — "Jelly-share" server plugin on each server (virtual library / channel of friends' content)
A plugin on each server: (1) exposes a peer API controller (catalog export with provider IDs, deltas from `ILibraryManager` events, short-lived stream-ticket minting); (2) imports peers' catalogs as **native library items** — preferably `.strm` files or placeholder items with an `IMediaSourceProvider` pointing at a local plugin endpoint that relays/redirects to the peer — or, simpler but less native, as an `IChannel`; (3) on 12.x optionally an `ISearchProvider` so friends' titles show in native search; (4) can attach "also available at Bob's" as extra media sources on items the owner already has.
- Pros: friends' content appears **natively in every Jellyfin client** (TV apps included) — closest to the Plex experience; local server mediates tokens (clients never see peer credentials); peer-to-peer, no central service.
- Cons: highest engineering cost; in-process plugin with full privileges (trust); one build per server line (net8/net9/net10) and breakage at each major (12.0 forced plugin removal); `.strm` items are not probed at scan time (no codec info until played) and thousands of files are written; double hop (peer -> local server -> client) when relaying; channel route has weaker client support; still needs server-to-server networking.

Most plausible path: **start with A's mechanism (restricted friend users + tokens via Quick Connect) as the security/permission foundation, add B as the unified catalog/aggregation layer, and treat C (native integration via plugin + `.strm`/`IMediaSourceProvider`) as a later phase** once the peer protocol is stable — C can reuse exactly the same friend-user tokens and catalog API.

Sources consulted (all accessed 2026-12-16): GitHub releases API and v12.0 notes (https://github.com/jellyfin/jellyfin/releases/tag/v12.0); jellyfin/jellyfin source on `master`, `release-12.z`, `release-10.11.z`, `release-10.10.z` (files cited inline); jellyfin-web `src/components/playback/playbackmanager.js`; https://github.com/jellyfin/jellyfin-plugin-template README; https://api.jellyfin.org; https://jellyfin.org/docs/general/server/plugins/ ; https://jellyfin.org/docs/general/post-install/networking/ ; Jellyfin forum/feature-request threads and third-party plugin repos cited inline (community sources, lower trust).
