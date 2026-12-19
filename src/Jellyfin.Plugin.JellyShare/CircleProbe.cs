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
/// never probed yet (no runtime), so a freshly synced title shows its runtime and subtitle tracks before anyone plays
/// it. It also reads their intro and credits markers, which Jellyfin would otherwise only ask for within 12 hours.
/// </summary>
public sealed class CircleProbeTask : ILibraryPostScanTask
{
    private readonly ILibraryManager _library;
    private readonly IProviderManager _providers;
    private readonly IFileSystem _fileSystem;
    private readonly IMediaSegmentManager _segments;
    private readonly ILogger<CircleProbeTask> _log;

    /// <summary>New titles whose markers are read right after the scan; past that, Jellyfin's 12-hour task reads them.</summary>
    private const int MarkersAfterScan = 200;

    public CircleProbeTask(ILibraryManager library, IProviderManager providers, IFileSystem fileSystem, IMediaSegmentManager segments, ILogger<CircleProbeTask> log)
    {
        _segments = segments;
        _library = library;
        _providers = providers;
        _fileSystem = fileSystem;
        _log = log;
    }

    public async Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (Plugin.Instance is not { } plugin)
        {
            return;
        }

        CircleCleanup.RemoveGone(_library, plugin.CircleRoot, _log);

        var unprobed = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode],
                Recursive = true,
                IsVirtualItem = false,
            })
            .Where(i => i.Path is { } p && p.StartsWith(plugin.CircleRoot, StringComparison.Ordinal) && i.RunTimeTicks is null or 0)
            .ToList();

        // A title with no reachable Copy would only fail, and be queued again at the next scan: it waits instead.
        var index = CopyIndex.Load(plugin.DataFolderPath);
        var state = CircleState.Load(plugin.DataFolderPath);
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

        foreach (var item in worth.Take(MarkersAfterScan))
        {
            await _segments.RunSegmentPluginProviders(item, _library.GetLibraryOptions(item), forceOverwrite: false, cancellationToken).ConfigureAwait(false);
        }

        progress.Report(100);
    }
}
