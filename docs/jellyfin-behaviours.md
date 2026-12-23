# Jellyfin behaviours Jelly Share relies on

Jelly Share runs inside Jellyfin and talks to other Jellyfin servers. Some of what it does only works because Jellyfin
behaves in a way it does not promise. This page lists those behaviours: for each, the code that relies on it and the
check that fails if a Jellyfin version changes it.

## Moving to a new Jellyfin version

1. Run `tests/matrix.sh unstable` (or the new tag). It runs every integration suite on fresh servers and records the
   new version's HTTP answers into `tests/JellyShare.Core.Tests/Contract/<tag>/`.
2. For each failed check, find it in the table below. The table says which behaviour changed and which code to adapt.
   Read `git diff` on the recorded answers too: a renamed field shows there before it breaks anything.
3. Change `<JellyfinVersion>` in `Directory.Build.props`. It is the only place the targeted version is written: the
   package references, the plugin's targetAbi, the test servers and CI read it from there.
4. Build. In-process API breaks surface as compile errors. Each of them is in `JellyfinHomeServer.cs` (library, user
   and task calls of the Sync), `CircleAccounts.cs` (users), `CircleProbe.cs`, `CircleSegments.cs` and `AndroidPhoneFilter.cs` (Jellyfin's
   extension points), `CircleContext.cs` and `Plugin.cs` (plugin lifecycle), or `Api/` (controllers).
5. Run `tests/matrix.sh` on the new targeted version, and commit its `Contract/<tag>` folder.

## The behaviours

Checks are named by the message the suite prints (`tests/integration/sync_check.py`, `playback_check.py`), or by
the test's name.

| Behaviour | Code that relies on it | Check |
|---|---|---|
| Jellyfin never probes a `.strm` during a scan: a Remote title has no runtime, streams or subtitle tracks until something asks for a probe. | `CircleProbe` and `CircleProbeTask` probe new titles after each scan; `IHomeServer.Reprobe` probes changed ones. ADR 0004. | sync: "over the cap, A sees an HLS source with a runtime"; playback: "under the cap, A sees both audio tracks, the PGS and the embedded text subtitles", "an episode the owner replaces with a two-audio file shows both tracks after a Sync" |
| A user policy with `ForceRemoteSourceTranscoding` makes every app play a `.strm` through the server, never from its URL. | `JellyfinHomeServer` (force relay in `EnsureLibrariesAsync`). Spike 01. | sync: "Sync forces the relay for users who see a Circle library", "client is told to play through A, not the .strm URL" |
| For a user with `ForceRemoteSourceTranscoding`, PlaybackInfo offers a `.strm` the client could play as is as a plain HTTP stream, on which the Android phone app closes (it requires HLS: `QueueManager.createVideoMediaSource`, 2.7.3). With `enableDirectPlay=false` it offers HLS instead, with `allowVideoStreamCopy=false&allowAudioStreamCopy=false` added, which would re-encode everything. | `AndroidPhoneFilter`, around the `MediaInfo.GetPostedPlaybackInfo` action (its name and its `itemId` and `enableDirectPlay` arguments), for the client named `Jellyfin for Android`, when the setting is on; `AndroidPhone.AllowCopy`. | sync: "with the setting on, the Android phone app gets a Remote title as HLS", "that HLS stream plays from the middle, and A copies the video instead of re-encoding it", "other apps and A's own titles are left alone" |
| jellyfin-web writes its display language in the page (`<html lang>`), and `web/ConfigurationPage` serves any file a plugin lists in `GetPages`, not only HTML. | `configPage.html` picks its language and fetches `JellyShare.fr.json` that way; if either stops working, the page stays in English. | none in the suites; unit: `FrenchTextTests` checks the texts only |
| When any scheduled task completes, Jellyfin drops every queued task that is not idle: a scan queued behind a running one is lost. | `JellyfinHomeServer.QueueScanAsync` and `ScanAsync` wait for the running scan (key `RefreshLibrary`, 30 minutes at most) before scanning. | sync: "a first Sync during a library scan still gets its titles indexed", "Sync now runs a Sync" |
| A library whose folder is empty looks like an unmounted disk: the scan keeps every item. | `CircleCleanup.RemoveGone` (via `IHomeServer.RemoveGone`, and after each scan). | sync: "... and A's library no longer lists them, series and seasons included", "A's library no longer lists carol's own title" |
| User data (watched, position, favourite) follows a title across a rename through its provider ids; but in one scan, a renamed title's data can go to whichever new item Jellyfin meets first, often one of its versions. | `CircleSync.RunAsync` scans new titles alone before writing their versions (two passes). Spike 04. | sync: "a title the owner renames keeps the viewer's favourite and resume position", "renamed back, it still has the watch state"; unit: `CircleSyncSequenceTests` |
| Files named `Name - label.strm` next to `Name.strm` become alternate versions of one item. | `CirclePlanner.Versions`. Spike 04. | sync: "A's Big Buck Bunny is one item offering the automatic choice first, then each owner's version", "carol's version plays" |
| For an episode, a version label holding a resolution like `1080p` becomes the primary version: the item gets a new id and loses its user data. | `CirclePlanner.Quality` writes 4K / Full HD / HD / SD instead. Spike 04. | unit: `CirclePlannerTests` only; no integration check has an episode in two versions |
| Trickplay images are never made for a `.strm` (`video.IsShortcut` in `TrickplayManager`). If that changed, the Home server would read whole files from the owners. | Nothing: Jelly Share gets this for free. | sync: "no trickplay images for Remote titles, while A's own title gets them" |
| Chapter images are never made for a `.strm` (the same skip in `ChapterManager`). | Nothing. | none: with the test media, extracting a local title's chapter images fails, so a check would have no control |
| Without a remote probe, Jellyfin's probe provider leaves a `.strm`'s runtime and tracks alone but clears its chapters, at every refresh; custom providers that are not `IPreRefreshProvider` run after it, in the same refresh, while the title is indexed. | `CircleMediaProvider` fills in the runtime, tracks and chapters from the owner's record of the file. `CircleProbeTask` only probes, after the whole scan, the titles it could not describe. | sync: "Remote titles show their runtime and tracks before being played", "a Remote title has its owner's chapters", "over the cap, the chapters are still the file's" |
| A media segment provider that returns the existing segments means "no change"; Jellyfin asks every 12 hours. | `CircleSegmentProvider`, `CircleMarkers` (decides when an owner is asked). | playback: "the owner's intro marker reaches the viewer, so clients offer Skip intro" |
| A new user has no password, may read every library and has most permissions on. | `CircleAccounts.CreateAsync` turns every permission off (new ones included), then grants a short list (`CircleAccount.Granted`), checks, and only then sets the password. | sync: "the Circle account has exactly the reviewed permissions" (`tests/integration/circle_policy.json` lists every field a Circle account has; a new field fails until reviewed) |
| PlaybackInfo picks the item's default subtitle unless told otherwise, and an HLS transcode burns a picture subtitle (PGS) into the video. `SubtitleStreamIndex = -1` means "no subtitle", but Jellyfin only takes it together with the file's `MediaSourceId` (`MediaInfoHelper.SetDeviceSpecificData`); without it, the -1 is dropped and the default comes back. | `MemberClient.OpenAsync`: over the cap it asks PlaybackInfo again for the file it picked, with its id and -1. The Home server handles subtitles itself. | unit: `No_subtitle_is_asked_for_so_the_owner_burns_none_in`; HTTP contract: `Over_the_cap_the_owner_transcode_burns_no_subtitle_and_its_segments_come_without_token` (the master playlist names no `SubtitleStreamIndex`) |

## Seen on the next version

Jellyfin 13.0.0 (`unstable`, build 2026122112, tested 2026-12-22):

- `POST /UserItems/{id}/UserData` answers 403 "User is not allowed to update this item user data" to every user who is
  not an administrator, on a Remote title or a local one, whatever `EnableUserPreferenceAccess` says (its default for a
  new user went from true to false). The sync check "a title the owner renames keeps the viewer's favourite and resume
  position" stops there, since it marks the title as a viewer would. Not caused by Jelly Share; to look at again on the
  next build, because apps mark favourites and resume positions this way.
- The HTTP contract, the playback suite and the release suite pass.

The HTTP answers of the other Members' servers (fields read, PlaybackInfo, HLS playlists) are checked by the HTTP
contract tests: `ContractTests` replays each recorded version's answers to `MemberClient`.
