using Jellyfin.Data.Enums;
using JellyShare.Core;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>One Sync: read every Member's Catalog and update the Circle libraries.</summary>
public sealed class CircleSyncTask : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IProviderManager _providers;
    private readonly IFileSystem _fileSystem;
    private readonly IHttpClientFactory _http;
    private readonly ITaskManager _tasks;
    private readonly IServerConfigurationManager _server;
    private readonly ILogger<CircleSyncTask> _log;

    public CircleSyncTask(ILibraryManager library, IUserManager users, IProviderManager providers, IFileSystem fileSystem, IHttpClientFactory http, ITaskManager tasks, IServerConfigurationManager server, ILogger<CircleSyncTask> log)
    {
        _library = library;
        _users = users;
        _providers = providers;
        _fileSystem = fileSystem;
        _http = http;
        _tasks = tasks;
        _server = server;
        _log = log;
    }

    public string Name => "Sync Circle";

    public const string TaskKey = "JellyShareSync";

    public string Key => TaskKey;

    public string Description => "Reads the other Members' Catalogs and updates the Circle libraries.";

    public string Category => "Jelly Share";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(6).Ticks },
    ];

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance ?? throw new InvalidOperationException("Plugin not loaded");
        var config = plugin.Configuration;
        var sync = new CircleSync(
            new MemberClient(_http.CreateClient(), config.DeviceId),
            plugin.CircleRoot,
            plugin.DataFolderPath,
            plugin.PlayUrls(_server));

        var members = plugin.Members();
        var report = await sync.RunAsync(OwnTitles(plugin.CircleRoot), members, cancellationToken).ConfigureAwait(false);
        progress.Report(80);

        foreach (var (member, status) in report.Members)
        {
            var level = status switch { MemberStatus.Reachable => LogLevel.Information, MemberStatus.Offline => LogLevel.Warning, _ => LogLevel.Error };
            _log.Log(level, "Jelly Share: Member {Member} is {Status}", member, status);
        }

        _log.LogInformation("Jelly Share: {Titles} Remote titles; changes {Changes}", report.RemoteTitles, string.Join(", ", report.Changes.Select(c => $"{c.Key}: {c.Value}")));

        CircleCleanup.RemoveGone(_library, plugin.CircleRoot, _log);
        var created = await EnsureLibrariesAsync(sync.Libraries).ConfigureAwait(false);
        await ForceRelayAsync(sync.Libraries).ConfigureAwait(false);
        if (report.VersionsWithheld > 0)
        {
            // New titles have versions: their own .strm must be scanned alone first, or a renamed title's watch state can
            // go to one of its versions. Scan now, then write the versions in a second pass.
            _log.LogInformation("Jelly Share: scanning {Titles} Remote titles before adding {Versions} versions", report.RemoteTitles, report.VersionsWithheld);
            await WaitForRunningScanAsync(cancellationToken).ConfigureAwait(false);
            await _library.ValidateMediaLibrary(new Progress<double>(), cancellationToken).ConfigureAwait(false);
            var versions = await sync.RunAsync(OwnTitles(plugin.CircleRoot), members, cancellationToken).ConfigureAwait(false);
            report = versions with { Reprobe = report.Reprobe.Concat(versions.Reprobe).Distinct(StringComparer.Ordinal).ToList() };
            created = false; // the scan above saw the libraries
        }

        if (created || report.Changed)
        {
            await QueueLibraryScanAsync(cancellationToken).ConfigureAwait(false);
        }

        Reprobe(report.Reprobe);

        progress.Report(100);
    }

    /// <summary>
    /// Starts a library scan that sees what this Sync wrote. A scan already running started before our writes and
    /// may miss them; and a request queued behind it is lost, because Jellyfin's task queue drops every queued task
    /// that is not idle as soon as any task (this Sync) completes. So wait for the running scan to end first.
    /// </summary>
    private async Task QueueLibraryScanAsync(CancellationToken cancellationToken)
    {
        await WaitForRunningScanAsync(cancellationToken).ConfigureAwait(false);
        _library.QueueLibraryScan();
    }

    private async Task WaitForRunningScanAsync(CancellationToken cancellationToken)
    {
        var scan = _tasks.ScheduledTasks.FirstOrDefault(t => t.ScheduledTask.Key == "RefreshLibrary");
        if (scan is not null && scan.State != TaskState.Idle)
        {
            _log.LogInformation("Jelly Share: waiting for the running library scan to end before scanning the Circle libraries");
            while (scan.State != TaskState.Idle)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>This Member's own titles: everything outside the Circle libraries.</summary>
    private List<Title> OwnTitles(string circleRoot)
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
            if (item.Path is { } path && path.StartsWith(circleRoot, StringComparison.Ordinal))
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

    /// <summary>
    /// Titles whose stream format changed (an owner's Circle bitrate cap changed, ADR 0005) or that got new subtitle
    /// files: probe them again, or this server keeps the format and the subtitle tracks it probed first.
    /// </summary>
    private void Reprobe(IReadOnlyList<string> paths)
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
            _log.LogInformation("Jelly Share: re-probing {Count} Remote titles (cap change or new subtitles)", paths.Count);
        }
    }

    /// <summary>Creates the Circle libraries the first time. Returns true if one was created.</summary>
    private async Task<bool> EnsureLibrariesAsync(IReadOnlyList<CircleLibrary> libraries)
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

        return created;
    }
}
