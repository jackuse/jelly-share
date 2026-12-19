using System.Text.Json;

namespace JellyShare.Core;

/// <summary>An intro, credits or other marker of a title, as Jellyfin's media segments give it (Type: Intro, Outro, Recap, Preview, Commercial).</summary>
public sealed record Marker(string Type, long StartTicks, long EndTicks);

/// <summary>What asking an owner for a Copy's markers gave.</summary>
public abstract record MarkersResult
{
    private MarkersResult()
    {
    }

    /// <summary>The owner answered; an empty list means the Copy has no markers (yet).</summary>
    public sealed record Read(IReadOnlyList<Marker> Markers) : MarkersResult;

    public sealed record Unavailable(string Reason) : MarkersResult;
}

/// <summary>Reads a Copy's markers on its owner's Home server. Production: <see cref="MemberClient"/>.</summary>
public interface IMarkerSource
{
    /// <summary>Never throws for anything the owner's server does; only for cancellation.</summary>
    Task<MarkersResult> ReadMarkersAsync(Member member, string itemId, CancellationToken ct);
}

/// <summary>
/// Intro and credits markers of Remote titles. They come from the owner of the first Copy, the one that plays, so their
/// times match the file. Jellyfin asks for every title every 12 hours: owners are only asked about a title they were
/// never asked about, a title now played from another Copy, one without markers a day later (the owner may analyse it
/// since), and one with markers a month later. Otherwise null tells Jellyfin to keep the markers it has.
/// </summary>
public sealed class CircleMarkers
{
    private static readonly TimeSpan RetryEmpty = TimeSpan.FromDays(1);
    private static readonly TimeSpan RetryFound = TimeSpan.FromDays(30);
    private const string FileName = "markers.log";

    private readonly IMarkerSource _owners;
    private readonly string _logPath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private Dictionary<string, Asked>? _asked;
    private int _lines;

    public CircleMarkers(IMarkerSource owners, string dataFolder, Func<DateTimeOffset>? clock = null)
    {
        _owners = owners;
        _logPath = Path.Combine(dataFolder, FileName);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>One line of the log: the last time a title's markers were asked for, from which Copy, and whether any were found.</summary>
    private sealed record Asked(string Key, string Member, string ItemId, DateTimeOffset At, bool Found);

    /// <summary>The markers to store for a title, or null to keep the ones already stored.</summary>
    public async Task<IReadOnlyList<Marker>?> FetchAsync(string key, IReadOnlyDictionary<string, IReadOnlyList<Copy>> index, IEnumerable<Member> members, CancellationToken ct)
    {
        if (!index.TryGetValue(key, out var copies) || copies.Count == 0)
        {
            return null;
        }

        var copy = copies[0];
        var member = members.FirstOrDefault(m => string.Equals(m.Name, copy.Member, StringComparison.OrdinalIgnoreCase));
        if (member is null)
        {
            return null; // left the Circle since the last Sync: the next Sync drops or re-points the title
        }

        var now = _clock();
        if (Log().TryGetValue(key, out var last) && last.Member == copy.Member && last.ItemId == copy.ItemId
            && now - last.At < (last.Found ? RetryFound : RetryEmpty))
        {
            return null;
        }

        if (await _owners.ReadMarkersAsync(member, copy.ItemId, ct).ConfigureAwait(false) is not MarkersResult.Read read)
        {
            return null;
        }

        Record(new Asked(key, copy.Member, copy.ItemId, now, read.Markers.Count > 0));
        return read.Markers;
    }

    private Dictionary<string, Asked> Log()
    {
        lock (_lock)
        {
            if (_asked is null)
            {
                _asked = new Dictionary<string, Asked>(StringComparer.Ordinal);
                if (File.Exists(_logPath))
                {
                    foreach (var line in File.ReadLines(_logPath))
                    {
                        _lines++;
                        try
                        {
                            if (JsonSerializer.Deserialize<Asked>(line) is { } a)
                            {
                                _asked[a.Key] = a;
                            }
                        }
                        catch (JsonException)
                        {
                            // a line cut by a crash: the title is simply asked again
                        }
                    }
                }
            }

            return _asked;
        }
    }

    /// <summary>Appends one line, so thousands of titles never rewrite a big file; compacts when old lines pile up.</summary>
    private void Record(Asked asked)
    {
        lock (_lock)
        {
            var log = Log();
            log[asked.Key] = asked;
            Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
            if (_lines + 1 > (2 * log.Count) + 2)
            {
                var tmp = _logPath + ".tmp";
                File.WriteAllLines(tmp, log.Values.Select(a => JsonSerializer.Serialize(a)));
                File.Move(tmp, _logPath, overwrite: true);
                _lines = log.Count;
            }
            else
            {
                File.AppendAllText(_logPath, JsonSerializer.Serialize(asked) + "\n");
                _lines++;
            }
        }
    }
}
