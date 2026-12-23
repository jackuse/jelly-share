using System.Collections.Concurrent;

namespace JellyShare.Core;

/// <summary>A chapter of a title's file.</summary>
public sealed record Chapter(long StartTicks, string? Name);

/// <summary>What an owner says of a Copy's file.</summary>
/// <param name="Raw">The owner sends the file as is. False over their cap: what plays is a transcode, with other tracks.</param>
/// <param name="SourceJson">The file (container, runtime, tracks) as Jellyfin's own MediaSourceInfo JSON, so nothing it knows is lost here.</param>
/// <param name="Chapters">Empty when the file has none, or they could not be read.</param>
public sealed record OwnerMedia(bool Raw, string SourceJson, IReadOnlyList<Chapter> Chapters);

/// <summary>Reads what a Copy's file holds on its owner's Home server. Production: <see cref="MemberClient"/>.</summary>
public interface IMediaReader
{
    /// <summary>Null when the owner cannot say. Never throws for anything their server does; only for cancellation.</summary>
    Task<OwnerMedia?> ReadMediaAsync(Member member, string itemId, CancellationToken ct, string? mediaSourceId = null);
}

/// <summary>
/// Describes a Remote title from its owner's own record of the file. Jellyfin asks while it indexes each title, long
/// before CircleProbeTask could probe it (that waits for the whole scan), so this must never hold a scan up: an owner who
/// does not answer is not asked again for a few minutes.
/// </summary>
public sealed class CircleMedia
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LeaveAlone = TimeSpan.FromMinutes(5);

    private readonly IMediaReader _owners;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _silent = new(StringComparer.OrdinalIgnoreCase);

    public CircleMedia(IMediaReader owners, Func<DateTimeOffset>? clock = null)
    {
        _owners = owners;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The file a Play URL would play: the first Copy whose owner answers, or a version's own file only.</summary>
    public async Task<OwnerMedia?> FetchAsync(string strmUrl, IReadOnlyDictionary<string, IReadOnlyList<Copy>> index, IEnumerable<Member> members, CancellationToken ct)
    {
        if (ProbePlan.KeyOf(strmUrl) is not { } key || !index.TryGetValue(key, out var copies))
        {
            return null;
        }

        var choice = ProbePlan.ChoiceOf(strmUrl);
        var byName = members.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var copy in copies)
        {
            if ((choice is not null && (copy.ItemId != choice.ItemId || !string.Equals(copy.Member, choice.Member, StringComparison.OrdinalIgnoreCase)))
                || !byName.TryGetValue(copy.Member, out var member)
                || (_silent.TryGetValue(copy.Member, out var since) && _clock() - since < LeaveAlone))
            {
                continue;
            }

            if (await AskAsync(member, copy.ItemId, choice?.SourceId, ct).ConfigureAwait(false) is { } media)
            {
                _silent.TryRemove(copy.Member, out _);
                return media;
            }

            _silent[copy.Member] = _clock();
        }

        return null;
    }

    private async Task<OwnerMedia?> AskAsync(Member member, string itemId, string? sourceId, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        try
        {
            return await _owners.ReadMediaAsync(member, itemId, limit.Token, sourceId).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
