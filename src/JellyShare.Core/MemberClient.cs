using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JellyShare.Core;

/// <summary>Result of logging in with a Circle account.</summary>
public sealed record CircleSession(string Token, string UserId);

/// <summary>Talks to another Member's Home server through the Jellyfin REST API, as their Circle account.</summary>
public sealed class MemberClient : ICatalogSource, ICopyStreams, IMarkerSource, IMediaReader
{
    private const int PageSize = 500;
    private readonly HttpClient _http;
    private readonly string _deviceId;

    public MemberClient(HttpClient http, string deviceId)
    {
        _http = http;
        _deviceId = deviceId;
    }

    /// <summary>How long an address may stay silent before <see cref="ProbeAsync"/> gives up: someone is waiting on the page.</summary>
    public TimeSpan ProbePatience { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Exchanges Circle account credentials for a token. The password is not kept.</summary>
    public async Task<CircleSession> AuthenticateAsync(Uri baseUrl, string userName, string password, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUrl, "Users/AuthenticateByName"))
        {
            Content = JsonContent.Create(new { Username = userName, Pw = password }),
        };
        req.Headers.Authorization = Auth(null);
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<AuthResult>(ct).ConfigureAwait(false)
                   ?? throw new InvalidOperationException("Empty authentication response");
        return new CircleSession(body.AccessToken, body.User.Id);
    }

    /// <summary>Says whether a Jellyfin answers at a friend's address, without logging in.</summary>
    public async Task<ServerProbe> ProbeAsync(Uri baseUrl, CancellationToken ct)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(ProbePatience);
        try
        {
            var info = await GetAsync<PublicInfoDto>(baseUrl, "System/Info/Public", null, patience.Token).ConfigureAwait(false);
            return info.Version is { Length: > 0 }
                ? new ServerProbe(true, info.ServerName, info.Version, null)
                : new ServerProbe(false, null, null, "something answers there, but not a Jellyfin");
        }
        catch (OperationCanceledException) when (patience.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return new ServerProbe(false, null, null, string.Create(CultureInfo.InvariantCulture, $"no answer after {ProbePatience.TotalSeconds:0.#} seconds"));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or NotSupportedException)
        {
            return new ServerProbe(false, null, null, ex is JsonException ? "something answers there, but not a Jellyfin" : ex.Message);
        }
    }

    /// <summary>
    /// Reads a Member's Catalog and says what their Home server's answer means:
    /// 401/403 is Revoked; no answer, an HTTP error or an unreadable body is Offline.
    /// </summary>
    public async Task<CatalogResult> ReadAsync(Member member, CancellationToken ct)
    {
        try
        {
            var (entries, cap) = await ReadCatalogAsync(member.BaseUrl, member.Token, ct).ConfigureAwait(false);
            return new CatalogResult.Read(entries, cap);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new CatalogResult.Revoked($"{(int)ex.StatusCode!} {ex.StatusCode}");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or NotSupportedException)
        {
            return new CatalogResult.Offline(ex.Message);
        }
    }

    /// <summary>
    /// Opens a Copy on the owner's Home server. The owner's Circle bitrate cap (the Circle account's
    /// RemoteClientBitrateLimit) is asked for explicitly, so the owner's server streams the raw file when
    /// it fits under the cap and transcodes otherwise, whether or not it sees this server as remote.
    /// </summary>
    public async Task<CopyOpen> OpenAsync(Member member, string itemId, string? range, CancellationToken ct, string? mediaSourceId = null)
    {
        try
        {
            var me = await GetAsync<ItemDto>(member.BaseUrl, "Users/Me", member.Token, ct).ConfigureAwait(false);
            var cap = me.Policy?.RemoteClientBitrateLimit is > 0 ? me.Policy.RemoteClientBitrateLimit : null;

            var info = await PlaybackInfoAsync(member, itemId, me.Id, cap, mediaSourceId, ct).ConfigureAwait(false);
            var source = ChooseSource(info, mediaSourceId);

            if (source.SupportsDirectStream || source.SupportsDirectPlay)
            {
                return await StreamAsync(new Uri(member.BaseUrl, $"Videos/{itemId}/stream?static=true&mediaSourceId={source.Id}&ApiKey={member.Token}"), range, ct).ConfigureAwait(false);
            }

            if (mediaSourceId is null)
            {
                // Over the cap: ask again for that file, since only with its id does the owner take "no subtitle".
                source = (await PlaybackInfoAsync(member, itemId, me.Id, cap, source.Id, ct).ConfigureAwait(false))?.MediaSources.FirstOrDefault(s => s.Id == source.Id) ?? source;
            }

            if (source.TranscodingUrl is not { } master)
            {
                return new CopyOpen.Unavailable(MemberStatus.Offline, "owner offers neither the file nor a transcode");
            }

            // Over the cap: follow the owner's master playlist to its variant playlist (ADR 0005).
            var masterUrl = new Uri(member.BaseUrl, WithToken(master.TrimStart('/'), member.Token));
            var masterBody = await GetTextAsync(masterUrl, member.Token, ct).ConfigureAwait(false);
            var variant = masterBody.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'))
                          ?? throw new InvalidOperationException("Empty master playlist");
            var variantUrl = new Uri(masterUrl, WithToken(variant, member.Token));
            return new CopyOpen.Hls(SegmentReferences(member, await GetTextAsync(variantUrl, member.Token, ct).ConfigureAwait(false), variantUrl));
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new CopyOpen.Unavailable(MemberStatus.Revoked, $"{(int)ex.StatusCode!} {ex.StatusCode}");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or NotSupportedException)
        {
            return new CopyOpen.Unavailable(MemberStatus.Offline, ex.Message);
        }
    }

    /// <summary>
    /// Several versions of one title (4K and 1080p files): Jellyfin lists the best first. Takes the first the owner sends
    /// as is, so a version under the cap plays raw instead of transcoding a bigger one. A chosen version is that file or
    /// nothing.
    /// </summary>
    private static MediaSourceDto ChooseSource(PlaybackInfoDto? info, string? mediaSourceId) =>
        mediaSourceId is not null
            ? info?.MediaSources.FirstOrDefault(s => s.Id == mediaSourceId) ?? throw new InvalidOperationException("The owner no longer has this version")
            : info?.MediaSources.FirstOrDefault(s => s.SupportsDirectStream || s.SupportsDirectPlay)
              ?? info?.MediaSources.FirstOrDefault()
              ?? throw new InvalidOperationException("No media source");

    /// <summary>Describes the file that <see cref="OpenAsync"/> would play, without opening it.</summary>
    public async Task<OwnerMedia?> ReadMediaAsync(Member member, string itemId, CancellationToken ct, string? mediaSourceId = null)
    {
        try
        {
            var me = await GetAsync<ItemDto>(member.BaseUrl, "Users/Me", member.Token, ct).ConfigureAwait(false);
            var cap = me.Policy?.RemoteClientBitrateLimit is > 0 ? me.Policy.RemoteClientBitrateLimit : null;
            var source = ChooseSource(await PlaybackInfoAsync(member, itemId, me.Id, cap, mediaSourceId, ct).ConfigureAwait(false), mediaSourceId);
            return new OwnerMedia(
                source.SupportsDirectStream || source.SupportsDirectPlay,
                JsonSerializer.Serialize(source.File ?? []),
                await ChaptersAsync(member, source.Id, me.Id, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>A file's chapters: in Jellyfin, a file's media source id is also its item's id. None if they cannot be read.</summary>
    private async Task<IReadOnlyList<Chapter>> ChaptersAsync(Member member, string sourceId, string userId, CancellationToken ct)
    {
        try
        {
            var item = await GetAsync<ItemDto>(member.BaseUrl, $"Items/{sourceId}?userId={userId}", member.Token, ct).ConfigureAwait(false);
            return (item.Chapters ?? []).Select(c => new Chapter(c.StartPositionTicks, c.Name)).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Asks the owner how it would send the item under the cap. With a file's id, it answers for that file and plays it
    /// with no subtitle: left out, the owner picks its default one and, over the cap, burns it into the transcode, while
    /// the viewer's server handles subtitles itself (copied files, or inside the raw file). Jellyfin ignores
    /// SubtitleStreamIndex without the MediaSourceId (MediaInfoHelper.SetDeviceSpecificData).
    /// </summary>
    private async Task<PlaybackInfoDto?> PlaybackInfoAsync(Member member, string itemId, string userId, long? cap, string? mediaSourceId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(member.BaseUrl, $"Items/{itemId}/PlaybackInfo?userId={userId}"))
        {
            Content = JsonContent.Create(
                new { DeviceProfile = RelayProfile, MaxStreamingBitrate = cap ?? NoBitrateLimit, AutoOpenLiveStream = false, MediaSourceId = mediaSourceId, SubtitleStreamIndex = mediaSourceId is null ? (int?)null : -1 },
                options: PascalCase),
        };
        req.Headers.Authorization = Auth(member.Token);
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<PlaybackInfoDto>(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads a Copy's intro and credits markers (Jellyfin's media segments). A 404 is an owner whose Jellyfin has no such
    /// API, so no markers; anything else that fails is Unavailable.
    /// </summary>
    public async Task<MarkersResult> ReadMarkersAsync(Member member, string itemId, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(member.BaseUrl, $"MediaSegments/{Uri.EscapeDataString(itemId)}"));
            req.Headers.Authorization = Auth(member.Token);
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (res.StatusCode == HttpStatusCode.NotFound)
            {
                return new MarkersResult.Read([]);
            }

            res.EnsureSuccessStatusCode();
            var page = await res.Content.ReadFromJsonAsync<SegmentsPage>(ct).ConfigureAwait(false);
            return new MarkersResult.Read((page?.Items ?? [])
                .Where(x => x.Type is not null && x.EndTicks > x.StartTicks)
                .Select(x => new Marker(x.Type!, x.StartTicks, x.EndTicks))
                .ToList());
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            return new MarkersResult.Unavailable(ex.Message);
        }
    }

    public async Task<CopyOpen> OpenSegmentAsync(Member member, string segment, string? range, CancellationToken ct)
    {
        try
        {
            return await StreamAsync(new Uri(member.BaseUrl, WithToken(segment, member.Token)), range, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            return new CopyOpen.Unavailable(MemberStatus.Offline, ex.Message);
        }
    }

    /// <summary>
    /// Jellyfin serves an item's HLS segments under videos/{id}/, the id plain or dashed. Anything else (another item, a
    /// way out of it, an escaped path) is not a segment of that item.
    /// </summary>
    public bool IsSegmentOf(string segment, string itemId)
    {
        var path = segment.Split('?')[0];
        var parts = path.Split('/');
        if (parts.Length < 3 || !string.Equals(parts[0], "videos", StringComparison.OrdinalIgnoreCase) || parts.Any(p => p is ".." or ".")
            || path.Contains('%', StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(parts[1].Replace("-", string.Empty, StringComparison.Ordinal), itemId.Replace("-", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Turns every segment line of a variant playlist into a token-free path on the owner's server.</summary>
    private static string SegmentReferences(Member member, string playlist, Uri playlistUrl)
    {
        var lines = playlist.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length > 0 && !line.StartsWith('#'))
            {
                lines[i] = WithoutToken(member.BaseUrl.MakeRelativeUri(new Uri(playlistUrl, line)).ToString());
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>Drops ApiKey/api_key from a relative URL; the token is added back server-side.</summary>
    private static string WithoutToken(string relative)
    {
        var q = relative.IndexOf('?', StringComparison.Ordinal);
        if (q < 0)
        {
            return relative;
        }

        var kept = relative[(q + 1)..].Split('&')
            .Where(p => !p.StartsWith("ApiKey=", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("api_key=", StringComparison.OrdinalIgnoreCase));
        var query = string.Join('&', kept);
        return query.Length == 0 ? relative[..q] : $"{relative[..q]}?{query}";
    }

    private static string WithToken(string relative, string token) =>
        relative.Contains("ApiKey=", StringComparison.OrdinalIgnoreCase) ? relative : $"{relative}{(relative.Contains('?', StringComparison.Ordinal) ? '&' : '?')}ApiKey={token}";

    private async Task<string> GetTextAsync(Uri url, string token, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = Auth(token);
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>GETs a stream on the owner's server; the response stays open inside the returned RemoteStream.</summary>
    private async Task<CopyOpen> StreamAsync(Uri url, string? range, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (range is not null)
        {
            req.Headers.TryAddWithoutValidation("Range", range);
        }

        var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        try
        {
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new CopyOpen.Unavailable(MemberStatus.Revoked, $"{(int)res.StatusCode} {res.StatusCode}");
            }

            if (!res.IsSuccessStatusCode)
            {
                return new CopyOpen.Unavailable(MemberStatus.Offline, $"{(int)res.StatusCode} {res.StatusCode}");
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in res.Headers.Concat(res.Content.Headers))
            {
                if (h.Key is "Content-Type" or "Content-Length" or "Content-Range" or "Accept-Ranges")
                {
                    headers[h.Key] = string.Join(", ", h.Value);
                }
            }

            var opened = new RemoteStream((int)res.StatusCode, headers, await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), res);
            res = null; // now owned by the RemoteStream
            return new CopyOpen.Opened(opened);
        }
        finally
        {
            res?.Dispose();
        }
    }

    /// <summary>Takes any file as is; above the cap, asks the owner for an H.264/AAC HLS transcode.</summary>
    private static readonly string[] TextSubtitleFormats = ["srt", "subrip", "ass", "ssa", "vtt", "webvtt", "mov_text"];

    private static readonly string[] ImageSubtitleFormats = ["pgssub", "pgs", "dvdsub", "dvbsub", "vobsub"];

    /// <summary>
    /// Stands for "no limit" where Jellyfin wants a bitrate (an int). Left out, a DeviceProfile limits
    /// streaming and static files to 8 Mbit/s, and the owner would transcode most 1080p files without any cap.
    /// </summary>
    private const int NoBitrateLimit = 1_000_000_000;

    private static readonly object RelayProfile = new
    {
        Name = "Jelly Share relay",
        MaxStreamingBitrate = NoBitrateLimit,
        MaxStaticBitrate = NoBitrateLimit,
        DirectPlayProfiles = new[] { new { Type = "Video" } },
        TranscodingProfiles = new[] { new { Type = "Video", Container = "ts", VideoCodec = "h264", AudioCodec = "aac", Protocol = "hls", Context = "Streaming", BreakOnNonKeyFrames = false } },
        ContainerProfiles = Array.Empty<object>(),
        CodecProfiles = Array.Empty<object>(),
        // Every subtitle is handled by the Home server (copied files, or streams inside the raw file):
        // without these, the owner burns in any subtitle it picks by default and transcodes.
        SubtitleProfiles = TextSubtitleFormats.Select(f => new { Format = f, Method = "External" })
            .Concat(TextSubtitleFormats.Concat(ImageSubtitleFormats).Select(f => new { Format = f, Method = "Embed" }))
            .ToArray(),
    };

    private static readonly JsonSerializerOptions PascalCase = new() { PropertyNamingPolicy = null };

    /// <summary>Reads everything the Circle account can see: movies and episodes, with their ids.</summary>
    public async Task<IReadOnlyList<CatalogEntry>> GetCatalogAsync(Uri baseUrl, string token, CancellationToken ct) =>
        (await ReadCatalogAsync(baseUrl, token, ct).ConfigureAwait(false)).Entries;

    private async Task<(IReadOnlyList<CatalogEntry> Entries, long? Cap)> ReadCatalogAsync(Uri baseUrl, string token, CancellationToken ct)
    {
        var me = await GetAsync<ItemDto>(baseUrl, "Users/Me", token, ct).ConfigureAwait(false);
        var cap = me.Policy?.RemoteClientBitrateLimit is > 0 ? me.Policy.RemoteClientBitrateLimit : null;
        var series = new Dictionary<string, ItemDto>(StringComparer.Ordinal);
        await foreach (var s in PagesAsync(baseUrl, token, me.Id, "Series", ct).ConfigureAwait(false))
        {
            series[s.Id] = s;
        }

        var entries = new List<CatalogEntry>();
        var several = new List<string>();
        await foreach (var item in PagesAsync(baseUrl, token, me.Id, "Movie,Episode", ct).ConfigureAwait(false))
        {
            if (string.Equals(item.LocationType, "Virtual", StringComparison.OrdinalIgnoreCase))
            {
                continue; // a missing episode placeholder, there is no file to play
            }

            var ids = item.ProviderIds ?? new Dictionary<string, string>();
            if (item.MediaSourceCount > 1)
            {
                several.Add(item.Id);
            }

            IReadOnlyList<SourceFile> sources = [new SourceFile(item.Id, Width(item.MediaStreams))];
            if (item.Type == "Movie")
            {
                entries.Add(new CatalogEntry(new Title(TitleKind.Movie, item.Name ?? string.Empty, item.ProductionYear, ids), item.Id, Subtitles(item), Media(item), sources));
            }
            else if (item.Type == "Episode")
            {
                series.TryGetValue(item.SeriesId ?? string.Empty, out var parent);
                entries.Add(new CatalogEntry(
                    new Title(
                        TitleKind.Episode,
                        item.Name ?? string.Empty,
                        item.ProductionYear,
                        ids,
                        SeriesName: parent?.Name ?? item.SeriesName,
                        SeriesYear: parent?.ProductionYear,
                        SeriesProviderIds: parent?.ProviderIds,
                        Season: item.ParentIndexNumber,
                        Episode: item.IndexNumber,
                        EpisodeEnd: item.IndexNumberEnd),
                    item.Id,
                    Subtitles(item),
                    Media(item),
                    sources));
            }
        }

        // Titles with several files at this owner (a 4K and a 1080p file): their files, asked only for them, since
        // MediaSources weighs as much as the whole item.
        var files = new Dictionary<string, IReadOnlyList<SourceFile>>(StringComparer.Ordinal);
        foreach (var chunk in several.Chunk(50))
        {
            var page = await GetAsync<ItemsPage>(baseUrl, $"Items?userId={me.Id}&ids={string.Join(',', chunk)}&fields=MediaSources&enableImages=false&enableUserData=false", token, ct).ConfigureAwait(false);
            foreach (var item in page.Items.Where(i => i.MediaSources is { Count: > 0 }))
            {
                files[item.Id] = item.MediaSources!.Select(m => new SourceFile(m.Id, Width(m.MediaStreams))).ToList();
            }
        }

        return (entries.Select(e => files.TryGetValue(e.ItemId, out var f) ? e with { Sources = f } : e).ToList(), cap);
    }

    private static int? Width(IEnumerable<StreamDto>? streams) =>
        streams?.FirstOrDefault(s => s.Type == "Video" && !s.IsExternal)?.Width;

    /// <summary>Downloads one external subtitle as text; null on any failure.</summary>
    public async Task<string?> ReadSubtitleAsync(Member member, string itemId, ExternalSubtitle subtitle, CancellationToken ct)
    {
        var ext = subtitle.Codec.ToLowerInvariant() switch { "subrip" => "srt", "webvtt" => "vtt", var c => c };
        try
        {
            return await GetTextAsync(new Uri(member.BaseUrl, $"Videos/{itemId}/{itemId}/Subtitles/{subtitle.Index}/Stream.{ext}"), member.Token, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>Sums up a file (runtime, then its own streams in order); null when the owner reported neither.</summary>
    private static string? Media(ItemDto item)
    {
        var streams = (item.MediaStreams ?? []).Where(s => !s.IsExternal).OrderBy(s => s.Index)
            .Select(s => s.Language is null ? $"{s.Type}:{s.Codec}" : $"{s.Type}:{s.Codec}:{s.Language}").ToList();
        if (item.RunTimeTicks is null && streams.Count == 0)
        {
            return null;
        }

        return string.Join('|', streams.Prepend(item.RunTimeTicks?.ToString(CultureInfo.InvariantCulture) ?? string.Empty));
    }

    private static List<ExternalSubtitle>? Subtitles(ItemDto item) =>
        item.MediaStreams?
            .Where(s => s.Type == "Subtitle" && s.IsExternal && s.Codec is not null)
            .Select(s => new ExternalSubtitle(s.Index, s.Codec!, s.Language, s.IsForced, s.IsHearingImpaired))
            .ToList() is { Count: > 0 } list ? list : null;

    private async IAsyncEnumerable<ItemDto> PagesAsync(Uri baseUrl, string token, string userId, string types, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        for (var start = 0; ; start += PageSize)
        {
            var path = string.Create(
                CultureInfo.InvariantCulture,
                $"Items?userId={userId}&recursive=true&includeItemTypes={types}&fields=ProviderIds,MediaStreams,MediaSourceCount&enableImages=false&enableUserData=false&startIndex={start}&limit={PageSize}");
            var page = await GetAsync<ItemsPage>(baseUrl, path, token, ct).ConfigureAwait(false);
            foreach (var item in page.Items)
            {
                yield return item;
            }

            if (page.Items.Count < PageSize || start + page.Items.Count >= page.TotalRecordCount)
            {
                yield break;
            }
        }
    }

    private async Task<T> GetAsync<T>(Uri baseUrl, string path, string? token, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUrl, path));
        req.Headers.Authorization = Auth(token);
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<T>(ct).ConfigureAwait(false)
               ?? throw new InvalidOperationException($"Empty response from {path}");
    }

    private AuthenticationHeaderValue Auth(string? token)
    {
        var value = $"Client=\"JellyShare\", Device=\"JellyShare\", DeviceId=\"{_deviceId}\", Version=\"0.1.0\"";
        return new AuthenticationHeaderValue("MediaBrowser", token is null ? value : $"{value}, Token=\"{token}\"");
    }

    private sealed record PublicInfoDto(string? ServerName, string? Version);

    private sealed record AuthResult(string AccessToken, ItemDto User);

    private sealed record PolicyDto(long? RemoteClientBitrateLimit);

    private sealed record StreamDto(string? Type, int Index, string? Codec, string? Language, bool IsExternal, bool IsForced, bool IsHearingImpaired, int? Width = null);

    private sealed record MediaSourceDto(string Id, bool SupportsDirectStream, bool SupportsDirectPlay, string? TranscodingUrl)
    {
        /// <summary>The rest of the source (container, runtime, tracks), handed over unread in OwnerMedia.</summary>
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, JsonElement>? File { get; set; }
    }

    private sealed record ChapterDto(long StartPositionTicks, string? Name);

    private sealed record PlaybackInfoDto(List<MediaSourceDto> MediaSources);

    private sealed record SegmentsPage(List<SegmentDto>? Items);

    private sealed record SegmentDto(string? Type, long StartTicks, long EndTicks);

    private sealed record ItemsPage(List<ItemDto> Items, int TotalRecordCount);

    private sealed record ItemDto(
        string Id,
        string? Name,
        string? Type,
        int? ProductionYear,
        Dictionary<string, string>? ProviderIds,
        string? SeriesId,
        string? SeriesName,
        int? ParentIndexNumber,
        int? IndexNumber,
        int? IndexNumberEnd,
        long? RunTimeTicks,
        string? LocationType,
        PolicyDto? Policy = null,
        List<StreamDto>? MediaStreams = null,
        int? MediaSourceCount = null,
        List<SourceDto>? MediaSources = null,
        List<ChapterDto>? Chapters = null);

    private sealed record SourceDto(string Id, List<StreamDto>? MediaStreams);
}
