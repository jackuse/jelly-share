using System.ComponentModel.DataAnnotations;
using JellyShare.Core;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellyShare.Api;

/// <summary>
/// The add-a-friend wizard of the config page, whose two halves can be done at different times: makes the friend's Circle account on this server (owner side), and
/// checks the friend's address before logging in to it (viewer side). Admin only.
/// </summary>
[ApiController]
[Route("JellyShare/Wizard")]
[Authorize(Policy = "RequiresElevation")]
public class WizardController : ControllerBase
{
    private readonly ILibraryManager _library;
    private readonly CircleAccounts _accounts;
    private readonly CircleContext _circle;

    public WizardController(ILibraryManager library, CircleAccounts accounts, CircleContext circle)
    {
        _library = library;
        _accounts = accounts;
        _circle = circle;
    }

    public sealed record LibraryView(string Id, string Name);

    /// <param name="Friend">The friend's name; the account is circle-&lt;friend&gt;.</param>
    /// <param name="LibraryIds">The libraries to share. Circle libraries are never shared: a friend's titles are not yours.</param>
    /// <param name="BitrateCapMbps">The Circle bitrate cap, in Mbit/s; 0 for none.</param>
    public sealed record NewAccount([Required] string Friend, [Required] string[] LibraryIds, double BitrateCapMbps);

    /// <summary>What to send the friend, once. The password is not kept by the plugin.</summary>
    public sealed record AccountView(string UserName, string Password, int Libraries, long? BitrateCap);

    public sealed record Friend([Required] string Name);

    /// <summary>A friend's Circle account and its new password, shown once.</summary>
    public sealed record PasswordView(string UserName, string Password);

    public sealed record Address([Required] string BaseUrl);

    /// <summary>The libraries this server can share: all but the Circle libraries.</summary>
    [HttpGet("Libraries")]
    public ActionResult<IEnumerable<LibraryView>> Libraries() =>
        Ok(Shareable().Select(f => new LibraryView(f.ItemId, f.Name)));

    /// <summary>Where this server stands with each friend: shared with them, connected to them, or both.</summary>
    [HttpGet("Links")]
    public ActionResult<IEnumerable<CircleLink>> Links() =>
        Ok(CircleLinks.Of(_circle.Configuration.Members.Select(m => m.Name), _accounts.EnabledUserNames()));

    /// <summary>Replaces the password of a friend's Circle account, when the one shown at its creation was lost.</summary>
    [HttpPost("CircleAccount/Password")]
    public async Task<ActionResult<PasswordView>> NewPassword([FromBody] Friend friend)
    {
        var made = await _accounts.NewPasswordAsync(friend.Name).ConfigureAwait(false);
        return made is null ? NotFound() : Ok(new PasswordView(made.UserName, made.Password));
    }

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

        if (_accounts.FreeName(request.Friend) is null)
        {
            var taken = CircleAccount.UserName(request.Friend);
            return Conflict($"A user named {taken} already exists. Enable it again if it is disabled, or delete it first, in Dashboard → Users.");
        }

        var cap = request.BitrateCapMbps > 0 ? (int)Math.Round(request.BitrateCapMbps * 1_000_000) : 0;
        var (name, password) = await _accounts.CreateAsync(request.Friend, chosen, cap).ConfigureAwait(false);
        return Ok(new AccountView(name, password, chosen.Length, cap > 0 ? cap : null));
    }

    /// <summary>Says whether a Jellyfin answers at a friend's address, without logging in.</summary>
    [HttpPost("Probe")]
    public async Task<ActionResult<ServerProbe>> Probe([FromBody] Address request, CancellationToken ct)
    {
        if (!Member.TryAddress(request.BaseUrl, out var url))
        {
            return BadRequest("Enter an http:// or https:// address, with the port, for example http://paul.tailnet.ts.net:8096");
        }

        return Ok(await _circle.Client().ProbeAsync(url, ct).ConfigureAwait(false));
    }

    private IEnumerable<MediaBrowser.Model.Entities.VirtualFolderInfo> Shareable()
    {
        return _library.GetVirtualFolders().Where(f => !f.Locations.Any(_circle.IsRemote));
    }
}
