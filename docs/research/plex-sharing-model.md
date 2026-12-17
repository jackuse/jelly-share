# Plex library sharing with friends: how it actually works

Status: complete (research date: 2026-12-16). Plex support articles were read directly (last-modified dates noted); forum-sourced points are flagged as community reports.

Purpose: understand precisely what Plex does when a server owner "shares libraries with friends", so we can decide what to replicate in a Jellyfin-to-Jellyfin friend catalog sharing tool.

## 1. What is shared and how it is restricted

Source: "Restricting the Shares", last modified 2026-02-21 — https://support.plex.tv/articles/204232573-restricting-the-shares/

- **Granularity is per server, then per library.** The owner picks a server and either grants all libraries or individual libraries. There is no per-item sharing except through Label/Rating filters (below). Invite wizard: "Select the server name to grant access to all libraries or you can unselect it to choose only individual libraries to share" — https://support.plex.tv/articles/201105738-creating-and-managing-server-shares/
- **Free tier = library-level only.** "All users can make use of basic server/library access ... by choosing which libraries to grant access to them." Finer restrictions need the **admin** to have Plex Pass.
- **Plex Pass restrictions (per friend):**
  - *Allow Downloads* toggle: friend can download to mobile devices (sync/offline). Plex warns that preparing downloads costs CPU and disk on the owner's server. Only the admin can download the raw file via the Web app.
  - *Ratings*: allow-list or exclude-list of content ratings (G, PG, R, TV-MA...) for movie and TV libraries.
  - *Labels*: owner tags items with arbitrary labels; share can allow or exclude labels. If ratings are set, labeled content is shared *in addition*; if no ratings are set, *only* labeled content is shared. Photo libraries cannot be label-filtered.
  - Side effect: rating/label restrictions disable "browse by Folder" for that library because folder names cannot be hidden. (Useful detail: filtering is enforced server-side in metadata queries, not by hiding files.)
- **Live TV & DVR** (OTA tuner on the server) can only be granted to **Plex Home** members, not to external friends.
- **Managed users** (Plex Home) get preset restriction profiles (age-based); custom rating/label filters require setting the profile to None.
- **Deny-lists by label** were a long-standing feature request (https://forums.plex.tv/t/feature-request-restrict-shared-content-by-denying-labels-and-ratings/127486); the current doc lists exclude for both.

## 2. Remote access, bandwidth, and the 2025 paywall

### Remote Access (owner side)
Source: "Remote Access", last modified 2026-09-08 — https://support.plex.tv/articles/200289506-remote-access/

- Server must be signed in to a plex.tv account. Remote Access exposes PMS port 32400; the server tries **UPnP or NAT-PMP** first, else the owner manually forwards an external port to internal 32400 and declares it ("Manually specify public port").
- Double-NAT / CGNAT breaks it (see troubleshooting). plex.tv tests reachability from the outside and reports "Fully accessible" or not.
- **Bandwidth controls (Plex Pass for the admin):** "Internet upload speed" (total upstream budget, in Mbps) and "Limit remote stream bitrate" (per-stream cap, e.g. 4 Mbps so several friends can stream at once). Download (sync) traffic scales back when streaming needs the upload.
- Browsing remotely is always free; only *playback* of personal video remotely is gated.

### Remote playback paywall (since 2025-04-29)
Source: "Requirements for Remote Playback of Personal Media", last modified 2026-04-10 — https://support.plex.tv/articles/requirements-for-remote-playback-of-personal-media/ ; "Remote Watch Pass Overview", last modified 2025-12-01 — https://support.plex.tv/articles/remote-watch-pass-overview/

- Remote video playback from a PMS requires one of: (a) the **server admin** has Plex Pass (covers every user of that server), (b) the **viewer** has Plex Pass, or (c) the **viewer** has a **Remote Watch Pass** (~US$2/month or ~$20/year; Plex Pass ~$7/month after the 2025 price rise).
- Remote Watch Pass is per-account; it covers Managed Accounts in the holder's Plex Home but "does not extend or apply to other full Plex accounts to which you have granted access."
- Music (Plexamp) and photos are exempt.
- "Remote" means the client cannot make a connection detected as local (same subnet). VPNs, containers without host networking, multi-subnet setups or DNS-rebinding protection can cause a local stream to be classified as remote — a common source of complaints.
- Enforcement rolled out per platform: mobile apps first (new experience), then web app, desktop, PlayStation, Xbox, Roku, smart TVs (smart TV enforcement around 2026-03, see §6). "Eventually all apps and platforms will be affected."
- Key product consequence for friend sharing: a friend of a non-Plex-Pass owner who watches from their own home is always "remote", so either the owner pays (~$7/mo or lifetime) or each friend pays. Friend sharing became a paid feature in practice.

### Relay (fallback when no direct connection)
Source: "Accessing a Server through Relay" — https://support.plex.tv/articles/216766168-accessing-a-server-through-relay/ ; "Bandwidth and Transcoding Limits" — https://support.plex.tv/?p=38823

- If the client cannot reach the server directly, PMS keeps an **outbound** secure connection to a Plex relay server and the client connects to the same relay; the stream is tunneled. With secure connections, TLS is **end-to-end** (relay does not terminate it; "only your Plex Media Server has the certificate"). Relay is on by default and can be disabled in server Network settings.
- **Cap: 2 Mbps per stream**, for Plex Pass and Remote Watch Pass users alike (forum reports say 1 Mbps historically for free accounts: https://forums.plex.tv/t/remote-access-bandwidth-limit/586227). Higher-bitrate content is **transcoded on the owner's server** down to fit. Downloads cannot go over Relay.
- Practically, Relay is a "last resort" that makes a server usable behind CGNAT but at ~480p–720p quality. Users report periodic relay outages (e.g. March 2026: https://forums.plex.tv/t/plex-relay-is-broken/937329).
- Owner-side caps (Plex Pass): total "Internet upload speed" (PMS uses at most 80% of it for streams), per-stream "Limit remote video quality", **"Remote streams allowed per user"** (max simultaneous remote streams per account), "Maximum simultaneous video transcode".

## 3. Identity, invitations and accounts

Sources: "Creating and Managing Server Shares" (last modified 2025-02-28) — https://support.plex.tv/articles/201105738-creating-and-managing-server-shares/ ; "Friends" — https://support.plex.tv/articles/friends/ ; "What is Plex Home" — https://support.plex.tv/articles/203815766-what-is-plex-home/ ; "Managed Accounts" — https://support.plex.tv/articles/203948776-managed-users/

- **Central identity is plex.tv.** Every server is "claimed" (signed in) to a plex.tv account; every viewer has a plex.tv account. Servers trust plex.tv-issued tokens; there is no server-to-server trust relationship. Sharing is "intended for use with family and close, personal friends."
- **Three distinct relationships** (often confused):
  1. **Library access ("share")**: owner grants a plex.tv account access to a server/libraries. Managed in *Settings > Manage Library Access > Grant Library Access*. Invite by username or email; non-users can sign up when accepting. Invite is delivered by email + in-app ("Library Invitations Received"), with a copyable accept link. Pending invites shown as "Library Request Sent".
  2. **Friend (social)**: optional plex.tv social link (profile, watch history, watchlist, ratings, activity feed). "You can be friends with someone without [library access]" and vice-versa. Offered as an optional last step of the share wizard. Removing a friend keeps library access.
  3. **Plex Home**: for people who "physically live together". Max **15 members** incl. admin; free accounts can only add Managed users, Plex Pass admins can also add full accounts. You can be in only one Home. Fast user switching, PIN codes, ratings profiles. **Managed users** have no email/password, cannot sign in on their own, can only get content from the Home admin's server. Live TV/DVR sharing is Home-only.
- **Friend/share count limit:** not documented officially; community reports converge on ~**100 total** (Home + shared users) — https://forums.plex.tv/t/adding-people/731579 (treat as unverified).
- **Per-item sharing ("Shared Media")**: since PMS 1.19.3 the owner can grant access to a single movie, show, season, episode, album, track, playlist, photo or album ("à la carte"). Appears to the recipient as a "Media" source under that server; auto-accepted if already friends; still subject to the recipient's rating/label restrictions. Notably, items from it do *not* show in Continue Watching — https://support.plex.tv/articles/shared-media/
- **How a friend's server appears in the client:** after accepting, the shared server appears in the friend's server/source list alongside their own (sidebar "More"/source picker), labeled with the owner's name; libraries can be pinned to the home sidebar. The client obtains the list from plex.tv (see §4).

## 4. Discovery and metadata: what goes through plex.tv vs. the owner's server

### Technical flow (from the reference client library python-plexapi, which mirrors official clients)
Source: python-plexapi `myplex.py` — https://python-plexapi.readthedocs.io/en/master/_modules/plexapi/myplex.html ; official PMS API reference — https://developer.plex.tv/pms/

1. Client signs in to plex.tv and gets an account token.
2. Client calls `GET https://plex.tv/api/v2/resources?includeHttps=1&includeRelay=1&includeIPv6=1`. plex.tv returns every server the account owns **or has been shared**, each with: `accessToken` (a **per-user, per-server token** minted by plex.tv for the shared user), `owned` (false for friends' servers), `presence` (online?), `publicAddressMatches`, `provides`, and a list of `connections` (`local`, `relay`, `ipv6`, `protocol`, `address`, `port`, `uri`).
3. Connection URIs are `https://<ip-dashed>.<machine-hash>.plex.direct:32400` — plex.tv runs DNS for `*.plex.direct` and issues each server a certificate so TLS works on raw IPs/ports (https://forums.plex.tv/t/documentation-around-the-warn-cert-tls-errors-plex-direct-sni-dns-overlay-etc/801991).
4. The client **races all candidate connections in parallel** (priority local > remote > relay, https > http; local connections are skipped for non-owned servers) and uses the first that answers.
5. From then on **all browsing is direct to the owner's PMS** (`/library/sections`, `/library/metadata/...`, `/hubs`, images, `/transcode/...`) using the shared `accessToken`. The PMS applies the share's library list and filters server-side. plex.tv does **not** hold or mirror the catalog of personal servers — Plex explicitly states "the feature is designed so that Plex does not know what content may be located on a personal Plex Media Server" (sync-watch-state article, below).

### Sharing management API (plex.tv side)
- Create share: `POST https://plex.tv/api/servers/{machineId}/shared_servers` with `server_id`, `shared_server{library_section_ids, invited_email|invited_id}`, `sharing_settings{allowSync, allowCameraUpload, allowChannels, filterMovies, filterTelevision, filterMusic}`.
- Update/remove: `PUT/DELETE https://plex.tv/api/v2/sharings/{userId}` and `.../shared_servers/{id}`.
- Filters are strings like `contentRating=G%2CPG|label=kids` with negation `contentRating!=`/`label!=`.
- So: **the share (ACL) lives on plex.tv**, the PMS fetches it (and the list of users/tokens) from plex.tv and enforces it locally.
- Friends/users list: `https://plex.tv/api/users/`; invites: `https://plex.tv/api/invites/requested` and `/requests`; Home users: `https://plex.tv/api/home/users`.

### Unified view across servers
- (Not verified against an official doc; based on general product knowledge.) The Plex apps show a home screen with hubs from multiple sources (own servers, friends' shared servers, free streaming) and a cross-source "Continue Watching" row (except per-item "Media" shares, see §3). Each library remains a separate source; there is no deduplicated merged library across servers. Libraries from friends' servers must be pinned to appear in the sidebar. The only true cross-server merge is the Discover "where to watch" lookup below.
- **Discover / Watchlist** live entirely on plex.tv's online metadata service (`discover.provider.plex.tv`, `metadata.provider.plex.tv`) keyed by Plex's global GUIDs (`plex://movie/...`). The watchlist is account-level, not server-level.

### "Where to watch" across servers (client-side fan-out, no central catalog)
Source: "Discover" — https://support.plex.tv/articles/discover/

- Discover's "universal details" page lists everywhere a title is playable: any PMS the account can access (owned **or shared by friends**), Plex's free Movies & Shows, and third-party streaming services. Search shows "More Ways to Watch"; a server name can show "+1" if several servers have the title.
- **Mechanism (important for us):** "personal servers are not sending lists of library content to Plex ... when you visit a Universal Details page, the Plex app asks the Plex Media Servers you have access to ... whether there are any items matching what you're viewing." I.e. the **client fans out a GUID lookup to every accessible server** in real time. Matching only works for libraries using the modern Plex Movie / Plex TV Series agents (shared global GUIDs). Discover is not available to Managed accounts.
- So Plex has no central index of friends' catalogs; aggregation is done in the client from per-server queries keyed by a shared global ID.

## 5. Streaming path and transcoding

- Playback goes client -> owner's PMS directly (or via Relay, §2). The **owner's server** does all direct play / direct stream / transcode work, chosen by the client's "remote quality" setting and the owner's caps (per-stream bitrate limit, total upload, max simultaneous transcodes, remote streams per user). Hardware-accelerated transcoding is a Plex Pass feature for the server admin.
- Owner sees friends' sessions in the server Dashboard (now playing, bandwidth, transcode reason) and can terminate streams (Plex Pass).
- Downloads (offline sync) for friends require the "Allow Downloads" share flag, may trigger transcodes on the owner's server, and cannot run over Relay.
- Secure connections: PMS obtains a per-server `*.plex.direct` certificate from plex.tv; Relay tunnels TLS end-to-end. Certificate provisioning depends on plex.tv (outages/429s break remote access: https://forums.plex.tv/t/stuck-plex-direct-certificate-unknown-ca-on-all-https-connections-macos/940241).

## 6. Watch state and social features

- **Per-server watch state:** each PMS stores watched/progress/ratings **per Plex account** in its own database (community-documented tables `metadata_item_settings` for state and `metadata_item_views` for history, keyed by account id; owner is account id 1) — https://forums.plex.tv/t/shared-users-watched-and-continue-watching-status-shows-on-pms-owners-account/369602 , https://forums.plex.tv/t/clear-watch-history-for-specific-user/862642. So a friend's progress on my movie lives **on my server**; the owner can see friends' play history in the Dashboard/History.
- **Account-level sync (opt-in, since PMS 1.27.2, 2022):** "Sync My Watch State and Ratings" pushes `{account id, global GUID, timestamp, watched|unwatched}` and ratings to plex.tv; every PMS the account can access pulls it (up to ~30 min delay; at startup and periodically). Effect: watching a film on a friend's server marks it watched on your own server and on Discover. Requires Plex Movie/TV agents (GUID match). Each user opts in individually; owner cannot force it. Synced data contains no indication of which server it came from — https://support.plex.tv/articles/sync-watch-state-and-ratings/. (Progress/resume offsets are not synced cross-server; only watched state + ratings.)
- **Social layer (Discover Together, 2023):** profiles, friends, Activity Feed (watched, rated, watchlisted, binge, shared messages/comments), per-item activity on detail pages, email/push digests, privacy settings per data type — https://support.plex.tv/articles/activity-feed/ . Personal-server activity only appears if watch-state sync is on.
- **Privacy backlash (Nov 2023):** "Week in Review" emails, on by default, showed friends (incl. people the user merely shared a server with) what they had watched; users reported being auto-friended with everyone they shared with — https://www.404media.co/plex-users-fear-discover-together-week-in-review-feature-will-leak-porn-habits-to-their-friends-and-family/ , https://forums.plex.tv/t/weekly-review-emails-data-leak/860206 . Lesson: watch activity across a friend network is highly sensitive; default must be private.

## 7. Timeline of recent changes (2023–2026)

| Date | Change | Source |
|---|---|---|
| 2023-11 | Discover Together "Week in Review" emails leak watch history to friends/sharees; backlash | 404 Media link above |
| 2025-03/04 | Plex Pass price rise (monthly ~$4.99 -> $6.99; lifetime $119.99 -> $249.99) and announcement of paid remote streaming | https://www.plex.tv/blog/important-2025-plex-updates/ , https://www.macrumors.com/2026/05/19/lifetime-plex-pass-price-increase/ |
| 2025-04-29 | Remote playback of personal video requires admin Plex Pass, viewer Plex Pass, or viewer Remote Watch Pass ($1.99/mo, $19.99/yr). Enforced first in the new mobile apps | https://support.plex.tv/articles/requirements-for-remote-playback-of-personal-media/ |
| 2025-09 | Plex data breach (emails, usernames, hashed passwords, auth data); forced password resets — the plex.tv central-identity dependency as a risk | https://www.bleepingcomputer.com/news/security/plex-tells-users-to-reset-passwords-after-new-data-breach/ |
| 2025-11 | Enforcement expanded to Roku (and web/desktop) | https://www.privacyguides.org/news/2025/11/26/plex-begins-enforcing-new-restrictions-on-remote-streaming-this-week/ , https://www.engadget.com/entertainment/streaming/plex-starts-paywalling-remote-streaming-to-tvs-beginning-with-its-roku-app-160535590.html |
| 2026-03-23 | Enforcement on Smart TVs (Samsung, LG, Vizio...), PlayStation, Xbox | https://forums.plex.tv/t/changes-coming-to-smart-tvs/937015 |
| 2026-07-01 | Lifetime Plex Pass $249.99 -> $749.99 (monthly/annual and Remote Watch Pass unchanged) | https://www.plex.tv/blog/new-lifetime-plex-pass-pricing/ |

- No change to the *mechanics* of friend sharing was found (still plex.tv invites, per-library ACL, labels/ratings); the change is economic: **friend sharing now effectively requires someone to pay**. Recurring complaints: paywall on a self-hosted feature, local streams misclassified as remote (VPN/Docker/subnets), Relay quality and outages, dependence on plex.tv (breach, cert/auth outages), unwanted social features, ad-driven app redesign. These are the main drivers cited by migration guides toward Jellyfin (e.g. https://www.xda-developers.com/replaced-plex-open-source-app-havent-looked-back/), whose cited downsides are: no Discover, no cross-server sharing, friends need local accounts per server, and owners must do their own networking (port forward / reverse proxy / VPN).

## 8. Emby, briefly

Source: https://emby.media/support/articles/Emby-Connect.html ; community: https://emby.media/community/topic/94266-how-can-i-share-my-server

- **Emby Connect** is an optional central account that is *linked* to a **local user on each server** (admin enters the friend's Connect username on a local account). Its "sole purpose ... is to help your devices locate your Emby Server"; "all connections are direct from your devices to your Emby Server" — **no relay**, no central catalog. Owner must make the server reachable (port forward / reverse proxy).
- Permissions are the regular per-local-user Emby settings (library access, parental rating, remote access allowed, bitrate limit, transcoding allowed, downloads, simultaneous streams). Emby Premiere is a per-server license; friends don't need their own to stream (community statements).
- Emby (and Jellyfin, which forked from it) has **no notion of federated/shared servers**: a friend is simply another local user on your server. Plex's "friend's server shows up in my app next to mine" is achieved in Emby only by the client listing multiple servers from the Connect account; there is no merged view or cross-server where-to-watch.

## Key takeaways for our design

1. **Plex's model is "central identity + direct connection", not federation.** plex.tv holds accounts, the share ACL (server + library ids + filters + flags) and the server directory (connection candidates, per-user access tokens). Catalogs and media never transit plex.tv; clients talk to each owner's server directly. We need a lightweight equivalent of the directory/invite piece (could be decentralized: friends exchange signed invites containing endpoint + token), not a catalog mirror.
2. **Per-friend, per-library ACL enforced by the owner's server** is the core product unit. Labels/ratings allow/deny filters and a download flag are the next layer; per-item sharing exists but is niche. In Jellyfin terms: one local (or proxy) user per friend with `EnabledFolders`, parental rating, tag block/allow lists, download and remote permissions maps almost 1:1.
3. **Cross-server aggregation in Plex is client-side fan-out by global ID** (Discover "where to watch" queries each accessible server for a GUID match). A merged "friends' catalogs" view can be built by querying each friend's server and joining on TMDB/IMDb/TVDB provider IDs, which Jellyfin exposes. Plex deliberately avoids a central index for privacy; we should too (or keep any index local to each user).
4. **Streaming always comes from the owner's server, which pays upload bandwidth and transcode CPU.** Owner-side controls matter: total upload budget, per-stream bitrate cap, remote streams per user, max transcodes. Jellyfin already has per-user remote bitrate limits and stream limits; our tool should surface them per friend.
5. **Connectivity is the hard part.** Plex needs UPnP/NAT-PMP or a manual port forward and falls back to a 2 Mbps relay (forcing transcodes) behind CGNAT. A relay that tunnels end-to-end TLS is a valuable fallback but expensive; an overlay (WireGuard/Tailscale-like) or user-provided reverse proxy may be the pragmatic equivalent. Parallel connection racing (local > direct remote > relay) is worth copying.
6. **Watch state for a friend lives on the owner's server**, per account. Plex adds an opt-in account-level sync of watched flag + ratings keyed by global ID (not resume position) so watching on a friend's server marks it watched at home. Copying this needs a stable cross-server user identity and provider-ID matching.
7. **Keep identity and social optional and private by default.** Plex separates "library access" from "friend" (social) from "Home" (household); conflating them (auto-friending sharees, opt-out activity emails) caused the 2023 backlash. Any activity feed among friends must be opt-in per data type.
8. **The 2025–2026 paywall made Plex friend sharing a paid feature** (owner Plex Pass or each friend $1.99/mo; lifetime now $749.99), with misclassified "remote" streams and dependence on plex.tv (2025 breach, cert/relay outages) as top complaints. A free, self-hosted Jellyfin alternative that avoids a mandatory central service directly addresses the reasons people leave Plex.
9. **What Jellyfin/Emby lack today relative to Plex:** a friend's server does not appear "in my app next to mine" with my own identity; friends need separate accounts on every server; no invite/accept flow; no cross-server where-to-watch or watch-state sync. These four gaps define the minimum viable feature set for "like Plex".
