using System.Net;
using JellyShare.Core;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyShare.Api;

/// <summary>
/// The URL inside every Circle .strm file. Only this Home server fetches it (clients are forced through the server,
/// docs/spikes/01-forced-relay.md), so it answers loopback requests carrying this install's secret only (PlayLinks).
/// It carries no Circle account token and must not be a way into friends' Catalogs for anyone who can reach this server.
/// </summary>
[ApiController]
[Route(CircleSync.PlayRoute)]
[AllowAnonymous]
public class PlayController : ControllerBase
{
    private readonly IHttpClientFactory _http;
    private readonly IServerConfigurationManager _server;
    private readonly ILogger<PlayController> _log;

    public PlayController(IHttpClientFactory http, IServerConfigurationManager server, ILogger<PlayController> log)
    {
        _http = http;
        _server = server;
        _log = log;
    }

    [HttpGet("{key}")]
    [HttpHead("{key}")]
    public async Task Play(
        string key,
        [FromQuery(Name = "c")] string? member,
        [FromQuery(Name = "i")] string? itemId,
        [FromQuery(Name = "v")] string? sourceId,
        CancellationToken ct)
    {
        if (!IsThisServer())
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var plugin = Plugin.Instance!;
        var config = plugin.Configuration;
        var client = new MemberClient(_http.CreateClient(), config.DeviceId);
        var members = config.Members.Select(m => new Member(m.Name, new Uri(m.BaseUrl.EndsWith('/') ? m.BaseUrl : m.BaseUrl + "/"), m.Token));
        var playback = new CirclePlayback(client, CopyIndex.Load(plugin.DataFolderPath), plugin.PlayUrls(_server));
        // A version's .strm names one Member's file (PlayLinks.Version); the title's own .strm leaves the choice to us.
        var choice = member is { Length: > 0 } && itemId is { Length: > 0 } && sourceId is { Length: > 0 } ? new VersionChoice(member, itemId, sourceId) : null;
        await WriteAsync(key, await playback.OpenAsync(key, members, Range, ct, choice).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    /// <summary>One segment of an over-cap HLS playlist, relayed from the Copy's owner (ADR 0005).</summary>
    [HttpGet("{key}/segment/{fileName}")]
    public async Task Segment(string key, [FromQuery(Name = "m")] string member, [FromQuery(Name = "p")] string path, CancellationToken ct)
    {
        if (!IsThisServer())
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var plugin = Plugin.Instance!;
        var config = plugin.Configuration;
        var client = new MemberClient(_http.CreateClient(), config.DeviceId);
        var members = config.Members.Select(m => new Member(m.Name, new Uri(m.BaseUrl.EndsWith('/') ? m.BaseUrl : m.BaseUrl + "/"), m.Token));
        var playback = new CirclePlayback(client, CopyIndex.Load(plugin.DataFolderPath), plugin.PlayUrls(_server));
        await WriteAsync(key, await playback.OpenSegmentAsync(key, member, path, members, Range, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Only this Home server's own media pipeline may call: from loopback, with this install's secret.
    /// Loopback alone is not enough behind a reverse proxy or `tailscale serve` on the same host.
    /// </summary>
    private bool IsThisServer() =>
        HttpContext.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip)
        && Plugin.Instance!.PlayUrls(_server).Accepts(Request.Query[PlayLinks.SecretParameter].ToString());

    private string? Range => Request.Headers.Range.ToString() is { Length: > 0 } r ? r : null;

    private async Task WriteAsync(string key, PlaybackOutcome outcome, CancellationToken ct)
    {
        switch (outcome)
        {
            case PlaybackOutcome.Playing playing:
                await using (playing.Stream.ConfigureAwait(false))
                {
                    _log.LogDebug("Jelly Share: streaming {Key} from {Member}", key, playing.Copy.Member);
                    Response.StatusCode = playing.Stream.StatusCode;
                    foreach (var (name, value) in playing.Stream.Headers)
                    {
                        Response.Headers[name] = value;
                    }

                    if (!HttpMethods.IsHead(Request.Method))
                    {
                        await playing.Stream.Body.CopyToAsync(Response.Body, ct).ConfigureAwait(false);
                    }
                }

                break;
            case PlaybackOutcome.UnknownTitle:
                Response.StatusCode = StatusCodes.Status404NotFound;
                break;
            case PlaybackOutcome.NoCopyAvailable none:
                _log.LogWarning("Jelly Share: no Copy of {Key} available: {Reasons}", key, string.Join("; ", none.Reasons));
                Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await Response.WriteAsync("No Copy available: " + string.Join("; ", none.Reasons), ct).ConfigureAwait(false);
                break;
        }
    }
}
