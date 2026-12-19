using JellyShare.Core;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellyShare.Api;

/// <summary>Circle-wide settings and the Sync, for the config page. Admin only.</summary>
[ApiController]
[Route("JellyShare")]
[Authorize(Policy = "RequiresElevation")]
public class CircleController : ControllerBase
{
    private readonly IServerConfigurationManager _server;
    private readonly ITaskManager _tasks;

    public CircleController(IServerConfigurationManager server, ITaskManager tasks)
    {
        _server = server;
        _tasks = tasks;
    }

    /// <param name="PlaybackBaseUrl">Set by hand; empty means automatic.</param>
    /// <param name="EffectivePlaybackBaseUrl">The address in use.</param>
    public sealed record SettingsView(
        string PlaybackBaseUrl,
        string EffectivePlaybackBaseUrl,
        DateTimeOffset? LastSync,
        int RemoteTitles,
        bool SyncRunning);

    public sealed record SettingsUpdate(string? PlaybackBaseUrl);

    [HttpGet("Settings")]
    public ActionResult<SettingsView> GetSettings()
    {
        var plugin = Plugin.Instance!;
        var state = CircleState.Load(plugin.DataFolderPath);
        return Ok(new SettingsView(
            plugin.Configuration.PlaybackBaseUrl,
            plugin.PlaybackBaseUrl(_server),
            state.LastSync,
            state.RemoteTitles,
            SyncWorker?.State is TaskState.Running or TaskState.Cancelling));
    }

    /// <summary>Changes the playback address. The .strm files are rewritten at the next Sync.</summary>
    [HttpPost("Settings")]
    public ActionResult<SettingsView> SaveSettings([FromBody] SettingsUpdate update)
    {
        var value = (update.PlaybackBaseUrl ?? string.Empty).Trim();
        if (value.Length > 0 && !(Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
        {
            return BadRequest("The playback address must be an http:// or https:// URL, or empty for automatic.");
        }

        var plugin = Plugin.Instance!;
        plugin.Configuration.PlaybackBaseUrl = value;
        plugin.SaveConfiguration();
        return GetSettings();
    }

    /// <summary>Starts a Sync now (the "Sync now" button).</summary>
    [HttpPost("Sync")]
    public ActionResult SyncNow()
    {
        if (SyncWorker is not { } worker)
        {
            return NotFound();
        }

        _tasks.QueueScheduledTask(worker.ScheduledTask, new TaskOptions());
        return Accepted();
    }

    private IScheduledTaskWorker? SyncWorker =>
        _tasks.ScheduledTasks.FirstOrDefault(t => t.ScheduledTask.Key == CircleSyncTask.TaskKey);
}
