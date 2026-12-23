using Jellyfin.Data.Enums;
using JellyShare.Core;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>
/// Jellyfin never probes a .strm on its own: until it does, a Remote title has no runtime, no subtitle tracks,
/// and a stream format that may be stale. This asks for that probe.
/// </summary>
internal static class CircleProbe
{
    public static void Queue(IProviderManager providers, IFileSystem fileSystem, BaseItem item, RefreshPriority priority) =>
        providers.QueueRefresh(
            item.Id,
            new MetadataRefreshOptions(new DirectoryService(fileSystem))
            {
                MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                ImageRefreshMode = MetadataRefreshMode.None,
                EnableRemoteContentProbe = true,
            },
            priority);
}

/// <summary>
/// After each library scan, drops Circle items whose .strm is gone (CircleCleanup), then probes the Remote titles
/// that still have no runtime: those CircleMediaProvider could not describe while they were indexed (over the owner's
/// cap, or the owner did not answer). It also reads the new titles' intro and credits markers, which Jellyfin would otherwise only ask for within 12 hours.
/// </summary>
public sealed class CircleProbeTask : ILibraryPostScanTask
{
    private readonly ILibraryManager _library;
    private readonly IProviderManager _providers;
    private readonly IFileSystem _fileSystem;
    private readonly IMediaSegmentManager _segments;
    private readonly CircleContext _circle;
    private readonly DescribedTitles _described;
    private readonly ILogger<CircleProbeTask> _log;

    /// <summary>New titles whose markers are read right after the scan; past that, Jellyfin's 12-hour task reads them.</summary>
    private const int MarkersAfterScan = 200;

    public CircleProbeTask(ILibraryManager library, IProviderManager providers, IFileSystem fileSystem, IMediaSegmentManager segments, CircleContext circle, DescribedTitles described, ILogger<CircleProbeTask> log)
    {
        _described = described;
        _circle = circle;
        _segments = segments;
        _library = library;
        _providers = providers;
        _fileSystem = fileSystem;
        _log = log;
    }

    public async Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        CircleCleanup.RemoveGone(_library, _circle, _log);

        var unprobed = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode],
                Recursive = true,
                IsVirtualItem = false,
            })
            .Where(i => _circle.IsRemote(i.Path) && i.RunTimeTicks is null or 0)
            .ToList();

        // A title with no reachable Copy would only fail, and be queued again at the next scan: it waits instead.
        var index = _circle.Copies();
        var state = _circle.State();
        var worth = unprobed.Where(i => File.Exists(i.Path) && ProbePlan.HasReachableCopy(File.ReadAllText(i.Path), index, state)).ToList();
        foreach (var item in worth)
        {
            CircleProbe.Queue(_providers, _fileSystem, item, RefreshPriority.Low);
        }

        if (unprobed.Count > 0)
        {
            _log.LogInformation(
                "Jelly Share: probing {Count} Remote titles never probed yet ({Waiting} wait for their owner to be reachable)",
                worth.Count,
                unprobed.Count - worth.Count);
        }

        var added = _described.Take().Distinct().Select(_library.GetItemById).OfType<BaseItem>();
        foreach (var item in worth.Concat(added).Take(MarkersAfterScan))
        {
            await _segments.RunSegmentPluginProviders(item, _library.GetLibraryOptions(item), forceOverwrite: false, cancellationToken).ConfigureAwait(false);
        }

        progress.Report(100);
    }
}
