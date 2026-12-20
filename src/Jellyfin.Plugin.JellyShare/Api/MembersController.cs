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
    private readonly IHttpClientFactory _http;

    public MembersController(IHttpClientFactory http)
    {
        _http = http;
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
        var state = CircleState.Load(Plugin.Instance!.DataFolderPath).Members;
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

        var member = new Member(m.Name, new Uri(m.BaseUrl.EndsWith('/') ? m.BaseUrl : m.BaseUrl + "/"), m.Token);
        var result = await new MemberClient(_http.CreateClient(), Config.DeviceId).ReadAsync(member, ct).ConfigureAwait(false);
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
        var baseUrl = member.BaseUrl.EndsWith('/') ? member.BaseUrl : member.BaseUrl + "/";
        CircleSession session;
        try
        {
            session = await new MemberClient(_http.CreateClient(), Config.DeviceId)
                .AuthenticateAsync(new Uri(baseUrl), member.UserName, member.Password, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or UriFormatException or TaskCanceledException)
        {
            return BadRequest($"Could not log in to {baseUrl} as {member.UserName}: {ex.Message}");
        }

        Config.Members.RemoveAll(m => string.Equals(m.Name, member.Name, StringComparison.OrdinalIgnoreCase));
        Config.Members.Add(new MemberConfig { Name = member.Name, BaseUrl = baseUrl, UserName = member.UserName, Token = session.Token });
        Plugin.Instance!.SaveConfiguration();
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

        var baseUrl = address.BaseUrl.Trim();
        baseUrl = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return BadRequest("The address must start with http:// or https://");
        }

        var result = await new MemberClient(_http.CreateClient(), Config.DeviceId).ReadAsync(new Member(m.Name, uri, m.Token), ct).ConfigureAwait(false);
        switch (result)
        {
            case CatalogResult.Offline offline:
                return BadRequest($"No Jellyfin answered at {baseUrl}: {offline.Reason}");
            case CatalogResult.Revoked:
                return BadRequest($"The server at {baseUrl} does not accept your Circle account: log in again with its password");
        }

        m.BaseUrl = baseUrl;
        Plugin.Instance!.SaveConfiguration();
        return Ok(View(m, CircleState.Load(Plugin.Instance.DataFolderPath).Members.GetValueOrDefault(m.Name)));
    }

    /// <summary>Removes a Member; their titles disappear at the next Sync.</summary>
    [HttpDelete("{name}")]
    public ActionResult Remove(string name)
    {
        if (Config.Members.RemoveAll(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            return NotFound();
        }

        Plugin.Instance!.SaveConfiguration();
        return NoContent();
    }

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;
}
