namespace JellyShare.Core;

/// <summary>An open stream from a Copy on another Member's Home server. Disposing it closes the connection.</summary>
public sealed class RemoteStream : IAsyncDisposable
{
    private readonly IDisposable? _owner;

    public RemoteStream(int statusCode, IReadOnlyDictionary<string, string> headers, Stream body, IDisposable? owner = null)
    {
        StatusCode = statusCode;
        Headers = headers;
        Body = body;
        _owner = owner;
    }

    public int StatusCode { get; }

    /// <summary>Content-Type, Content-Length, Content-Range, Accept-Ranges as the owner sent them.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    public Stream Body { get; }

    public async ValueTask DisposeAsync()
    {
        await Body.DisposeAsync().ConfigureAwait(false);
        _owner?.Dispose();
    }
}

/// <summary>What trying one Copy gave.</summary>
public abstract record CopyOpen
{
    private CopyOpen()
    {
    }

    public sealed record Opened(RemoteStream Stream) : CopyOpen;

    /// <summary>Over the cap: the owner's HLS variant playlist, and its URL to resolve segment lines against.</summary>
    public sealed record Hls(string Playlist, Uri PlaylistUrl) : CopyOpen;

    /// <summary>The Copy cannot be played now; Status says why (Offline or Revoked).</summary>
    public sealed record Unavailable(MemberStatus Status, string Reason) : CopyOpen;
}

/// <summary>Opens a Copy's stream on its owner's Home server. Production: <see cref="MemberClient"/>.</summary>
public interface ICopyStreams
{
    /// <summary>
    /// Never throws for anything the owner's server does; only for cancellation. With a media source id, plays that file
    /// of the item; otherwise the first the owner can send as is.
    /// </summary>
    Task<CopyOpen> OpenAsync(Member member, string itemId, string? range, CancellationToken ct, string? mediaSourceId = null);

    /// <summary>Opens a path on the owner's server (an HLS segment), adding the Circle account token server-side.</summary>
    Task<CopyOpen> OpenPathAsync(Member member, string path, string? range, CancellationToken ct);
}

/// <summary>A version the viewer picked in Jellyfin's version list: one Member's Copy, and one of its files.</summary>
public sealed record VersionChoice(string Member, string ItemId, string SourceId);

/// <summary>What pressing play on a Remote title gave.</summary>
public abstract record PlaybackOutcome
{
    private PlaybackOutcome()
    {
    }

    public sealed record Playing(RemoteStream Stream, Copy Copy) : PlaybackOutcome;

    /// <summary>The key is not a Remote title (stale .strm, or removed since the last Sync).</summary>
    public sealed record UnknownTitle : PlaybackOutcome;

    /// <summary>Every Copy was tried; one reason per Copy, e.g. "paul: Offline (timeout)".</summary>
    public sealed record NoCopyAvailable(IReadOnlyList<string> Reasons) : PlaybackOutcome;
}

/// <summary>
/// Plays a Remote title: tries its Copies in index order and streams the first one available,
/// falling back to the next Copy when a Member is Offline or Revoked. Over the owner's cap the stream is the owner's
/// HLS playlist, rewritten so every segment goes through this Home server (ADR 0005); only segments of the
/// title's own Copies can be fetched that way.
/// </summary>
public sealed class CirclePlayback
{
    public const string HlsContentType = "application/vnd.apple.mpegurl";

    private readonly ICopyStreams _streams;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<Copy>> _index;
    private readonly PlayLinks _links;

    public CirclePlayback(ICopyStreams streams, IReadOnlyDictionary<string, IReadOnlyList<Copy>> index, PlayLinks links)
    {
        _streams = streams;
        _index = index;
        _links = links;
    }

    /// <summary>
    /// Plays a title: its Copies in order with fallback, or, for a chosen version, that Copy and file only, since another
    /// file is not what the viewer picked. A chosen Copy must be one of the title's, so the URL opens nothing else.
    /// </summary>
    public async Task<PlaybackOutcome> OpenAsync(string key, IEnumerable<Member> members, string? range, CancellationToken ct, VersionChoice? choice = null)
    {
        if (!_index.TryGetValue(key, out var copies))
        {
            return new PlaybackOutcome.UnknownTitle();
        }

        if (choice is not null)
        {
            var chosen = copies.FirstOrDefault(c => string.Equals(c.Member, choice.Member, StringComparison.OrdinalIgnoreCase) && c.ItemId == choice.ItemId);
            if (chosen is null)
            {
                return new PlaybackOutcome.UnknownTitle();
            }

            copies = [chosen];
        }

        var byName = members.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var reasons = new List<string>();
        foreach (var copy in copies)
        {
            if (!byName.TryGetValue(copy.Member, out var member))
            {
                continue; // the Member left the Circle since the last Sync
            }

            switch (await _streams.OpenAsync(member, copy.ItemId, range, ct, choice?.SourceId).ConfigureAwait(false))
            {
                case CopyOpen.Opened opened:
                    return new PlaybackOutcome.Playing(opened.Stream, copy);
                case CopyOpen.Hls hls:
                    var body = System.Text.Encoding.UTF8.GetBytes(Rewrite(key, member, hls));
                    var headers = new Dictionary<string, string> { ["Content-Type"] = HlsContentType, ["Content-Length"] = body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                    return new PlaybackOutcome.Playing(new RemoteStream(200, headers, new MemoryStream(body)), copy);
                case CopyOpen.Unavailable u:
                    reasons.Add($"{copy.Member}: {u.Status} ({u.Reason})");
                    break;
            }
        }

        return new PlaybackOutcome.NoCopyAvailable(reasons);
    }

    /// <summary>Relays one HLS segment of a Copy of this title. Anything else is an UnknownTitle.</summary>
    public async Task<PlaybackOutcome> OpenSegmentAsync(string key, string memberName, string path, IEnumerable<Member> members, string? range, CancellationToken ct)
    {
        var member = members.FirstOrDefault(m => string.Equals(m.Name, memberName, StringComparison.OrdinalIgnoreCase));
        var copy = _index.TryGetValue(key, out var copies)
            ? copies.FirstOrDefault(c => string.Equals(c.Member, memberName, StringComparison.OrdinalIgnoreCase) && IsUnderItem(path, c.ItemId))
            : null;
        if (member is null || copy is null)
        {
            return new PlaybackOutcome.UnknownTitle();
        }

        return await _streams.OpenPathAsync(member, path, range, ct).ConfigureAwait(false) switch
        {
            CopyOpen.Opened opened => new PlaybackOutcome.Playing(opened.Stream, copy),
            CopyOpen.Unavailable u => new PlaybackOutcome.NoCopyAvailable([$"{copy.Member}: {u.Status} ({u.Reason})"]),
            _ => new PlaybackOutcome.NoCopyAvailable([$"{copy.Member}: unexpected answer for a segment"]),
        };
    }

    private string Rewrite(string key, Member member, CopyOpen.Hls hls)
    {
        var lines = hls.Playlist.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var absolute = new Uri(hls.PlaylistUrl, line);
            var relative = member.BaseUrl.MakeRelativeUri(absolute).ToString();
            var fileName = Uri.EscapeDataString(absolute.Segments[^1]); // ffmpeg's HLS reader wants a known extension
            lines[i] = _links.Segment(key, fileName, member.Name, WithoutToken(relative));
        }

        return string.Join('\n', lines);
    }

    /// <summary>Drops ApiKey/api_key from a relative URL; the token is added back server-side.</summary>
    internal static string WithoutToken(string relative)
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

    /// <summary>True when the path is a video path of that item, in plain or dashed id form, with no way out of it.</summary>
    private static bool IsUnderItem(string path, string itemId)
    {
        var pathOnly = path.Split('?')[0];
        var parts = pathOnly.Split('/');
        if (parts.Length < 3 || !string.Equals(parts[0], "videos", StringComparison.OrdinalIgnoreCase) || parts.Any(p => p is ".." or ".") || pathOnly.Contains('%', StringComparison.Ordinal) || pathOnly.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(parts[1].Replace("-", string.Empty, StringComparison.Ordinal), itemId.Replace("-", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
    }
}
