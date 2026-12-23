using System.ComponentModel.DataAnnotations;
using JellyShare.Core;
using Jellyfin.Plugin.JellyShare.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellyShare.Api;

/// <summary>Adds and removes Members. Admin only.</summary>
[ApiController]
[Route("JellyShare/Members")]
[Authorize(Policy = "RequiresElevation")]
public class MembersController : ControllerBase
{
    private readonly CircleContext _circle;

    public MembersController(CircleContext circle)
    {
        _circle = circle;
    }

    public sealed record NewMember([Required] string Name, [Required] string BaseUrl, [Required] string UserName, [Required] string Password);

    /// <summary>A Member as the config page shows it. Status fields come from the last Sync; null before the first one.</summary>
    public sealed record MemberView(
        string Name,
        string BaseUrl,
        string UserName,
        string? Status = null,
        string? Reason = null,
        int? Titles = null,
        long? BitrateCap = null,
        DateTimeOffset? LastReachable = null,
        int Unidentified = 0,
        IReadOnlyList<string>? UnidentifiedNames = null);

    /// <summary>Result of asking a Member for their Catalog right now.</summary>
    public sealed record CheckView(string Status, string? Reason, int? Titles, long? BitrateCap);

    [HttpGet]
    public ActionResult<IEnumerable<MemberView>> List()
    {
        var state = _circle.State().Members;
        return Ok(Config.Members.Select(m => View(m, state.GetValueOrDefault(m.Name))));
    }

    /// <summary>Asks the Member for their Catalog now, without changing anything.</summary>
    [HttpPost("{name}/Check")]
    public async Task<ActionResult<CheckView>> Check(string name, CancellationToken ct)
    {
        var m = Config.Members.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (m is null)
        {
            return NotFound();
        }

        var member = new Member(m.Name, Member.Address(m.BaseUrl), m.Token);
        var result = await _circle.Client().ReadAsync(member, ct).ConfigureAwait(false);
        return Ok(result switch
        {
            CatalogResult.Read read => new CheckView(nameof(MemberStatus.Reachable), null, read.Entries.Count, read.BitrateCap),
            CatalogResult.Offline offline => new CheckView(nameof(MemberStatus.Offline), offline.Reason, null, null),
            CatalogResult.Revoked revoked => new CheckView(nameof(MemberStatus.Revoked), revoked.Reason, null, null),
            _ => throw new InvalidOperationException("Unknown Catalog result"),
        });
    }

    private static MemberView View(MemberConfig m, MemberState? s) =>
        new(m.Name, m.BaseUrl, m.UserName, s?.Status.ToString(), s?.Reason, s?.Titles, s?.BitrateCap, s?.LastReachable, s?.Unidentified ?? 0, s?.UnidentifiedNames);

    /// <summary>
    /// Logs in with the Circle account the Member created for us, and keeps only the token. Adding a Member who is
    /// already there replaces them: that is how new credentials are entered after a Revoked account is re-enabled.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<MemberView>> Add([FromBody] NewMember member, CancellationToken ct)
    {
        if (!Member.TryAddress(member.BaseUrl, out var address))
        {
            return BadRequest("The address must start with http:// or https://");
        }

        var baseUrl = address.OriginalString;
        CircleSession session;
        try
        {
            session = await _circle.Client()
                .AuthenticateAsync(address, member.UserName, member.Password, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return BadRequest($"Could not log in to {baseUrl} as {member.UserName}: {ex.Message}");
        }

        Config.Members.RemoveAll(m => string.Equals(m.Name, member.Name, StringComparison.OrdinalIgnoreCase));
        Config.Members.Add(new MemberConfig { Name = member.Name, BaseUrl = baseUrl, UserName = member.UserName, Token = session.Token });
        _circle.SaveConfiguration();
        return Ok(View(Config.Members[^1], null));
    }

    public sealed record NewAddress([Required] string BaseUrl);

    /// <summary>
    /// Moves a Member to a new address (a new Tailscale name, a new domain) without their password: the token belongs to
    /// their Home server, not to its address, so it is kept once their Catalog reads at the new address. Their titles
    /// and play links stay as they are.
    /// </summary>
    [HttpPost("{name}/Address")]
    public async Task<ActionResult<MemberView>> MoveAddress(string name, [FromBody] NewAddress address, CancellationToken ct)
    {
        var m = Config.Members.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (m is null)
        {
            return NotFound();
        }

        if (!Member.TryAddress(address.BaseUrl, out var uri))
        {
            return BadRequest("The address must start with http:// or https://");
        }

        var baseUrl = uri.OriginalString;

        // First without the token: quick when nothing answers, and it names the server that does.
        var probe = await _circle.Client().ProbeAsync(uri, ct).ConfigureAwait(false);
        if (!probe.Answers)
        {
            return BadRequest($"No Jellyfin answered at {baseUrl}: {probe.Reason}");
        }

        var result = await _circle.Client().ReadAsync(new Member(m.Name, uri, m.Token), ct).ConfigureAwait(false);
        switch (result)
        {
            case CatalogResult.Offline offline:
                return BadRequest($"The server at {baseUrl} answered, but its titles could not be read: {offline.Reason}");
            case CatalogResult.Revoked:
                return BadRequest($"{probe.ServerName} answered at {baseUrl}, but does not accept your Circle account. Check that it is {m.Name}'s server; if it is, log in again with the password");
        }

        m.BaseUrl = baseUrl;
        _circle.SaveConfiguration();
        return Ok(View(m, _circle.State().Members.GetValueOrDefault(m.Name)));
    }

    /// <summary>Removes a Member; their titles disappear at the next Sync.</summary>
    [HttpDelete("{name}")]
    public ActionResult Remove(string name)
    {
        if (Config.Members.RemoveAll(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            return NotFound();
        }

        _circle.SaveConfiguration();
        return NoContent();
    }

    private PluginConfiguration Config => _circle.Configuration;
}
