using System.ComponentModel.DataAnnotations;
using JellyShare.Core;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyShare.Api;

/// <summary>
/// The add-a-friend wizard of the config page: makes the friend's Circle account on this server (owner side), and
/// checks the friend's address before logging in to it (viewer side). Admin only.
/// </summary>
[ApiController]
[Route("JellyShare/Wizard")]
[Authorize(Policy = "RequiresElevation")]
public class WizardController : ControllerBase
{
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<WizardController> _log;

    public WizardController(ILibraryManager library, IUserManager users, IHttpClientFactory http, ILogger<WizardController> log)
    {
        _library = library;
        _users = users;
        _http = http;
        _log = log;
    }

    public sealed record LibraryView(string Id, string Name);

    /// <param name="Friend">The friend's name; the account is circle-&lt;friend&gt;.</param>
    /// <param name="LibraryIds">The libraries to share. Circle libraries are never shared: a friend's titles are not yours.</param>
    /// <param name="BitrateCapMbps">The Circle bitrate cap, in Mbit/s; 0 for none.</param>
    public sealed record NewAccount([Required] string Friend, [Required] string[] LibraryIds, double BitrateCapMbps);

    /// <summary>What to send the friend, once. The password is not kept by the plugin.</summary>
    public sealed record AccountView(string UserName, string Password, int Libraries, long? BitrateCap);

    public sealed record Address([Required] string BaseUrl);

    /// <summary>The libraries this server can share: all but the Circle libraries.</summary>
    [HttpGet("Libraries")]
    public ActionResult<IEnumerable<LibraryView>> Libraries() =>
        Ok(Shareable().Select(f => new LibraryView(f.ItemId, f.Name)));

    /// <summary>Makes the friend's Circle account: a restricted user that can read the chosen libraries and nothing else.</summary>
    [HttpPost("CircleAccount")]
    public async Task<ActionResult<AccountView>> CreateAccount([FromBody] NewAccount request)
    {
        var shareable = Shareable().ToDictionary(f => f.ItemId, StringComparer.OrdinalIgnoreCase);
        var chosen = request.LibraryIds.Where(shareable.ContainsKey).Select(Guid.Parse).Distinct().ToArray();
        if (chosen.Length == 0)
        {
            return BadRequest("Choose at least one of your libraries to share.");
        }

        if (request.BitrateCapMbps < 0)
        {
            return BadRequest("The bitrate cap cannot be negative.");
        }

        var name = CircleAccount.UserName(request.Friend);
        if (_users.GetUserByName(name) is not null)
        {
            return Conflict($"A user named {name} already exists. Use it, or delete it first in Dashboard → Users.");
        }

        // A new Jellyfin user has no password and may read every library: restrict it first, then set the password,
        // and delete it if anything fails, so no open account is ever left behind.
        var user = await _users.CreateUserAsync(name).ConfigureAwait(false);
        string password;
        int cap;
        try
        {
            cap = request.BitrateCapMbps > 0 ? (int)Math.Round(request.BitrateCapMbps * 1_000_000) : 0;
            var policy = _users.GetUserDto(user, null).Policy;
            policy.IsAdministrator = false;
            policy.IsHidden = true;
            policy.EnableAllFolders = false;
            policy.EnabledFolders = chosen;
            policy.RemoteClientBitrateLimit = cap;
            policy.EnableRemoteAccess = true;
            policy.EnableMediaPlayback = true;
            policy.EnableVideoPlaybackTranscoding = true; // over the cap, the owner's server transcodes
            policy.EnablePlaybackRemuxing = true;
            policy.EnableContentDeletion = false;
            policy.EnableContentDeletionFromFolders = [];
            policy.EnableContentDownloading = false;
            policy.EnableMediaConversion = false;
            policy.EnableLiveTvAccess = false;
            policy.EnableLiveTvManagement = false;
            policy.EnablePublicSharing = false;
            policy.EnableRemoteControlOfOtherUsers = false;
            policy.EnableSharedDeviceControl = false;
            policy.EnableCollectionManagement = false;
            policy.EnableSubtitleManagement = false;
            policy.EnableSyncTranscoding = false;
            await _users.UpdatePolicyAsync(user.Id, policy).ConfigureAwait(false);
            password = CircleAccount.NewPassword();
            await _users.ChangePassword(user.Id, password).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Jelly Share: could not set up the Circle account {User}; deleting it", name);
            await _users.DeleteUserAsync(user.Id).ConfigureAwait(false);
            throw;
        }

        _log.LogInformation("Jelly Share: made the Circle account {User} ({Libraries} libraries, cap {Cap} bit/s)", name, chosen.Length, cap);
        return Ok(new AccountView(name, password, chosen.Length, cap > 0 ? cap : null));
    }

    /// <summary>Says whether a Jellyfin answers at a friend's address, without logging in.</summary>
    [HttpPost("Probe")]
    public async Task<ActionResult<ServerProbe>> Probe([FromBody] Address request, CancellationToken ct)
    {
        if (!Uri.TryCreate(request.BaseUrl.EndsWith('/') ? request.BaseUrl : request.BaseUrl + "/", UriKind.Absolute, out var url)
            || url.Scheme is not ("http" or "https"))
        {
            return BadRequest("Enter an http:// or https:// address, with the port, for example http://paul.tailnet.ts.net:8096");
        }

        return Ok(await new MemberClient(_http.CreateClient(), Plugin.Instance!.Configuration.DeviceId).ProbeAsync(url, ct).ConfigureAwait(false));
    }

    private IEnumerable<MediaBrowser.Model.Entities.VirtualFolderInfo> Shareable()
    {
        var circleRoot = Plugin.Instance!.CircleRoot;
        return _library.GetVirtualFolders().Where(f => !f.Locations.Any(l => l.StartsWith(circleRoot, StringComparison.Ordinal)));
    }
}
