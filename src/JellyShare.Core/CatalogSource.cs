namespace JellyShare.Core;

/// <summary>Another Member of the Circle, as this Home server reaches them.</summary>
public sealed record Member(string Name, Uri BaseUrl, string Token);

/// <summary>How a Member's Home server answered at the last Sync (see GLOSSARY: Member status).</summary>
public enum MemberStatus
{
    Reachable,
    Offline,
    Revoked,
}

/// <summary>What asking a Member for their Catalog gave.</summary>
public abstract record CatalogResult
{
    private CatalogResult()
    {
    }

    public abstract MemberStatus Status { get; }

    /// <summary>The Catalog was read: the Member is Reachable. BitrateCap is their Circle bitrate cap (null: none).</summary>
    public sealed record Read(IReadOnlyList<CatalogEntry> Entries, long? BitrateCap = null) : CatalogResult
    {
        public override MemberStatus Status => MemberStatus.Reachable;
    }

    /// <summary>No answer, or nothing readable: keep the last Catalog read.</summary>
    public sealed record Offline(string Reason) : CatalogResult
    {
        public override MemberStatus Status => MemberStatus.Offline;
    }

    /// <summary>The Member refused our Circle account: drop their titles now.</summary>
    public sealed record Revoked(string Reason) : CatalogResult
    {
        public override MemberStatus Status => MemberStatus.Revoked;
    }
}

/// <summary>Where a Sync gets each Member's Catalog from. Production: <see cref="MemberClient"/>.</summary>
public interface ICatalogSource
{
    /// <summary>Never throws for anything the Member's server does; only for cancellation.</summary>
    Task<CatalogResult> ReadAsync(Member member, CancellationToken ct);

    /// <summary>The text of one external subtitle, or null if it could not be fetched (retried at the next Sync).</summary>
    Task<string?> ReadSubtitleAsync(Member member, string itemId, ExternalSubtitle subtitle, CancellationToken ct);
}
