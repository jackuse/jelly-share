using Jellyfin.Data.Enums;
using JellyShare.Core;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>
/// The Home server as the Sync needs it, on Jellyfin's in-process interfaces. Every library, user and task call of a
/// Sync is here, so a Jellyfin upgrade that changes them breaks this file only; the order of the calls is
/// CircleSync.RunAsync's (tested in JellyShare.Core). The Jellyfin behaviours relied on are listed in
/// docs/jellyfin-behaviours.md.
/// </summary>
public sealed class JellyfinHomeServer : IHomeServer
{
    /// <summary>Jellyfin's library scan task (its ScheduledTask.Key).</summary>
    private const string ScanTaskKey = "RefreshLibrary";

    /// <summary>How long to wait for a running scan to end before scanning anyway.</summary>
    private static readonly TimeSpan ScanWait = TimeSpan.FromMinutes(30);

    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IProviderManager _providers;
    private readonly IFileSystem _fileSystem;
    private readonly ITaskManager _tasks;
    private readonly CircleContext _circle;
    private readonly ILogger<JellyfinHomeServer> _log;

    public JellyfinHomeServer(ILibraryManager library, IUserManager users, IProviderManager providers, IFileSystem fileSystem, ITaskManager tasks, CircleContext circle, ILogger<JellyfinHomeServer> log)
    {
        _library = library;
        _users = users;
        _providers = providers;
        _fileSystem = fileSystem;
        _tasks = tasks;
        _circle = circle;
        _log = log;
    }

    public IReadOnlyList<Title> OwnTitles()
    {
        var items = _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode],
            Recursive = true,
            IsVirtualItem = false,
        });

        var own = new List<Title>();
        foreach (var item in items)
        {
            if (_circle.IsRemote(item.Path))
            {
                continue;
            }

            switch (item)
            {
                case Episode e:
                    own.Add(new Title(
                        TitleKind.Episode,
                        e.Name ?? string.Empty,
                        e.ProductionYear,
                        e.ProviderIds,
                        SeriesName: e.SeriesName,
                        SeriesProviderIds: e.Series?.ProviderIds,
                        Season: e.ParentIndexNumber,
                        Episode: e.IndexNumber));
                    break;
                default:
                    own.Add(new Title(TitleKind.Movie, item.Name ?? string.Empty, item.ProductionYear, item.ProviderIds));
                    break;
            }
        }

        return own;
    }

    public void RemoveGone() => CircleCleanup.RemoveGone(_library, _circle, _log);

    public async Task<bool> EnsureLibrariesAsync(IReadOnlyList<CircleLibrary> libraries, CancellationToken ct)
    {
        var existing = _library.GetVirtualFolders().SelectMany(f => f.Locations).ToHashSet(StringComparer.Ordinal);
        var created = false;
        foreach (var library in libraries)
        {
            Directory.CreateDirectory(library.Path);
            if (existing.Contains(library.Path))
            {
                continue;
            }

            var type = library.Kind == LibraryKind.Movies ? CollectionTypeOptions.movies : CollectionTypeOptions.tvshows;
            var options = new LibraryOptions { PathInfos = [new MediaPathInfo(library.Path)] };
            await _library.AddVirtualFolder(library.Name, type, options, false).ConfigureAwait(false);
            _log.LogInformation("Jelly Share: created library {Name} at {Path}", library.Name, library.Path);
            created = true;
        }

        await ForceRelayAsync(libraries).ConfigureAwait(false);
        return created;
    }

    public async Task ScanAsync(CancellationToken ct)
    {
        await WaitForRunningScanAsync(ct).ConfigureAwait(false);
        await _library.ValidateMediaLibrary(new Progress<double>(), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A scan already running started before our writes and may miss them; and a request queued behind it is lost,
    /// because Jellyfin's task queue drops every queued task that is not idle as soon as any task (this Sync)
    /// completes. So wait for the running scan to end first.
    /// </summary>
    public async Task QueueScanAsync(CancellationToken ct)
    {
        await WaitForRunningScanAsync(ct).ConfigureAwait(false);
        _library.QueueLibraryScan();
    }

    public void Reprobe(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            if (_library.FindByPath(path, false) is not { } item)
            {
                continue; // not indexed yet: CircleProbeTask probes it after the scan
            }

            CircleProbe.Queue(_providers, _fileSystem, item, RefreshPriority.High);
        }

        if (paths.Count > 0)
        {
            _log.LogInformation("Jelly Share: re-probing {Count} Remote titles (cap change, new file or new subtitles)", paths.Count);
        }
    }

    private async Task WaitForRunningScanAsync(CancellationToken ct)
    {
        var scan = _tasks.ScheduledTasks.FirstOrDefault(t => t.ScheduledTask.Key == ScanTaskKey);
        if (scan is null || scan.State == TaskState.Idle)
        {
            return;
        }

        _log.LogInformation("Jelly Share: waiting for the running library scan to end before scanning the Circle libraries");
        var deadline = DateTime.UtcNow + ScanWait;
        while (scan.State != TaskState.Idle)
        {
            if (DateTime.UtcNow > deadline)
            {
                _log.LogWarning("Jelly Share: the running library scan did not end within {Minutes} minutes; scanning anyway", ScanWait.TotalMinutes);
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Every local user who can see a Circle library gets ForceRemoteSourceTranscoding, so their apps play Remote
    /// titles through this server instead of fetching the .strm URL themselves (docs/spikes/01-forced-relay.md).
    /// </summary>
    private async Task ForceRelayAsync(IReadOnlyList<CircleLibrary> libraries)
    {
        var paths = libraries.Select(l => l.Path).ToHashSet(StringComparer.Ordinal);
        var circleIds = _library.GetVirtualFolders()
            .Where(f => f.Locations.Any(paths.Contains))
            .Select(f => Guid.Parse(f.ItemId))
            .ToHashSet();

        foreach (var user in _users.GetUsers().ToList())
        {
            var policy = _users.GetUserDto(user, null).Policy;
            var seesCircle = policy.EnableAllFolders || (policy.EnabledFolders ?? []).Any(circleIds.Contains);
            if (seesCircle && !policy.ForceRemoteSourceTranscoding)
            {
                policy.ForceRemoteSourceTranscoding = true;
                await _users.UpdatePolicyAsync(user.Id, policy).ConfigureAwait(false);
                _log.LogInformation("Jelly Share: forced relay for user {User}", user.Username);
            }
        }
    }
}
