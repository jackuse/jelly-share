namespace JellyShare.Core;

/// <summary>
/// The Home server a Sync runs on, as the Sync needs it: what it holds, and the scans and probes that make it see
/// what the Sync wrote. The plugin's adapter calls Jellyfin, and hides how (which task to wait for, which policy
/// to set); tests use one kept in memory. CircleSync.RunAsync decides the order.
/// </summary>
public interface IHomeServer
{
    /// <summary>This Member's own titles: everything outside the Circle libraries.</summary>
    IReadOnlyList<Title> OwnTitles();

    /// <summary>
    /// Removes from the library the Circle items whose .strm is gone. The scan does not always do it: a Circle
    /// library left empty looks like an unmounted disk, and keeps every item.
    /// </summary>
    void RemoveGone();

    /// <summary>
    /// Makes sure each Circle library exists, and that every local user who can see one plays it through this
    /// server (never from the .strm URL itself). Returns true if a library was created.
    /// </summary>
    Task<bool> EnsureLibrariesAsync(IReadOnlyList<CircleLibrary> libraries, CancellationToken ct);

    /// <summary>Scans the libraries now, and returns once the scan has seen everything written so far.</summary>
    Task ScanAsync(CancellationToken ct);

    /// <summary>Makes sure a scan that sees everything written so far will run, without waiting for it.</summary>
    Task QueueScanAsync(CancellationToken ct);

    /// <summary>Probes these .strm files again: their stream format or subtitle tracks may have changed.</summary>
    void Reprobe(IReadOnlyList<string> paths);
}
