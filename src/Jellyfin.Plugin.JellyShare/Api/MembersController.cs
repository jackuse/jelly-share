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

    public sealed record MemberView(string Name, string BaseUrl, string UserName);

    [HttpGet]
    public ActionResult<IEnumerable<MemberView>> List() =>
        Ok(Config.Members.Select(m => new MemberView(m.Name, m.BaseUrl, m.UserName)));

    /// <summary>Logs in with the Circle account the Member created for us, and keeps only the token.</summary>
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
        return Ok(new MemberView(member.Name, baseUrl, member.UserName));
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
