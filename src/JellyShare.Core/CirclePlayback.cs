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

    /// <summary>
    /// Over the cap: the owner's HLS variant playlist. Every segment line is already a segment reference: a token-free
    /// path on the owner's server, to hand back to <see cref="ICopyStreams.OpenSegmentAsync"/>.
    /// </summary>
    public sealed record Hls(string Playlist) : CopyOpen;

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

    /// <summary>Opens a segment reference of an <see cref="CopyOpen.Hls"/> playlist, adding the Circle account token server-side.</summary>
    Task<CopyOpen> OpenSegmentAsync(Member member, string segment, string? range, CancellationToken ct);

    /// <summary>True when a segment reference can only be a segment of that item: nothing else on the owner's server.</summary>
    bool IsSegmentOf(string segment, string itemId);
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
            ? copies.FirstOrDefault(c => string.Equals(c.Member, memberName, StringComparison.OrdinalIgnoreCase) && _streams.IsSegmentOf(path, c.ItemId))
            : null;
        if (member is null || copy is null)
        {
            return new PlaybackOutcome.UnknownTitle();
        }

        return await _streams.OpenSegmentAsync(member, path, range, ct).ConfigureAwait(false) switch
        {
            CopyOpen.Opened opened => new PlaybackOutcome.Playing(opened.Stream, copy),
            CopyOpen.Unavailable u => new PlaybackOutcome.NoCopyAvailable([$"{copy.Member}: {u.Status} ({u.Reason})"]),
            _ => new PlaybackOutcome.NoCopyAvailable([$"{copy.Member}: unexpected answer for a segment"]),
        };
    }

    /// <summary>Points every segment line at this Home server, which relays it from the owner.</summary>
    private string Rewrite(string key, Member member, CopyOpen.Hls hls)
    {
        var lines = hls.Playlist.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var segment = lines[i].Trim();
            if (segment.Length == 0 || segment.StartsWith('#'))
            {
                continue;
            }

            var fileName = Uri.EscapeDataString(segment.Split('?')[0].Split('/')[^1]); // ffmpeg's HLS reader wants a known extension
            lines[i] = _links.Segment(key, fileName, member.Name, segment);
        }

        return string.Join('\n', lines);
    }
}
