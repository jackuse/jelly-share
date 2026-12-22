using JellyShare.Core;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>
/// The scheduled task that runs a Sync (CircleSync.RunAsync) on this Home server (JellyfinHomeServer), then logs
/// what it did and checks the Circle accounts.
/// </summary>
public sealed class CircleSyncTask : IScheduledTask
{
    private readonly JellyfinHomeServer _home;
    private readonly CircleAccounts _accounts;
    private readonly CircleContext _circle;
    private readonly ILogger<CircleSyncTask> _log;

    public CircleSyncTask(JellyfinHomeServer home, CircleAccounts accounts, CircleContext circle, ILogger<CircleSyncTask> log)
    {
        _home = home;
        _accounts = accounts;
        _circle = circle;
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
        var sync = new CircleSync(_circle.Client(), _circle.CircleRoot, _circle.DataFolder, _circle.PlayLinks());
        var report = await sync.RunAsync(_home, _circle.Members(), cancellationToken).ConfigureAwait(false);

        foreach (var (member, status) in report.Members)
        {
            var level = status switch { MemberStatus.Reachable => LogLevel.Information, MemberStatus.Offline => LogLevel.Warning, _ => LogLevel.Error };
            _log.Log(level, "Jelly Share: Member {Member} is {Status}", member, status);
        }

        _log.LogInformation("Jelly Share: {Titles} Remote titles; changes {Changes}", report.RemoteTitles, string.Join(", ", report.Changes.Select(c => $"{c.Key}: {c.Value}")));
        if (report.VersionsAddedAfterScan > 0)
        {
            _log.LogInformation("Jelly Share: scanned new Remote titles before adding their {Versions} versions", report.VersionsAddedAfterScan);
        }

        _accounts.WarnAboutDeviations();
        progress.Report(100);
    }
}
