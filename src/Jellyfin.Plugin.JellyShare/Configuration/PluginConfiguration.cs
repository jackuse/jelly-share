using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.JellyShare.Configuration;

/// <summary>Another Member of the Circle, reached through their Circle account.</summary>
public class MemberConfig
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Their Home server, e.g. http://paul-server.tailnet.ts.net:8096/.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    public string UserName { get; set; } = string.Empty;

    /// <summary>Token of the Circle account. The password is never stored.</summary>
    public string Token { get; set; } = string.Empty;
}

public class PluginConfiguration : BasePluginConfiguration
{
    public List<MemberConfig> Members { get; set; } = [];

    /// <summary>
    /// How this Home server reaches itself. Written into every .strm file; only this server fetches it,
    /// because clients are forced through the server (docs/spikes/01-forced-relay.md).
    /// Empty means automatic: localhost on the server's own HTTP port and base URL (PlaybackAddress).
    /// </summary>
    public string PlaybackBaseUrl { get; set; } = string.Empty;

    /// <summary>Offer Remote titles as HLS to the Android phone app, which closes on what Jellyfin offers it otherwise (AndroidPhoneFilter).</summary>
    public bool AndroidPhoneHls { get; set; }

    public string DeviceId { get; set; } = string.Empty;

    /// <summary>Secret carried by every Play URL (PlayLinks); generated on first load.</summary>
    public string PlaySecret { get; set; } = string.Empty;
}
