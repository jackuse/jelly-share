using Jellyfin.Plugin.JellyShare.Configuration;
using JellyShare.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>Jelly Share: shows the other Members' titles in Circle libraries on this Home server.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        if (string.IsNullOrEmpty(Configuration.DeviceId))
        {
            Configuration.DeviceId = "jellyshare-" + Guid.NewGuid().ToString("N");
            SaveConfiguration();
        }

        if (string.IsNullOrEmpty(Configuration.PlaySecret))
        {
            Configuration.PlaySecret = PlayLinks.NewSecret();
            SaveConfiguration();
        }

        // 0.1.0 stored the old hard-coded default; nobody could set it by hand, so it means "automatic".
        if (Configuration.PlaybackBaseUrl == "http://localhost:8096")
        {
            Configuration.PlaybackBaseUrl = string.Empty;
            SaveConfiguration();
        }
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Jelly Share";

    public override Guid Id => Guid.Parse("6b7f4a52-6d2c-4a8e-9d51-3c1f0e7b2a90");

    public override string Description => "Share Jellyfin catalogs inside a small Circle of friends, without copying files.";

    /// <summary>Folder holding the Circle libraries (one sub-folder per library).</summary>
    public string CircleRoot => Path.Combine(DataFolderPath, "circle");

    /// <summary>The Members as configured, with their tokens.</summary>
    public IEnumerable<Member> Members() =>
        Configuration.Members.Select(m => new Member(m.Name, new Uri(m.BaseUrl.EndsWith('/') ? m.BaseUrl : m.BaseUrl + "/"), m.Token));

    /// <summary>The playback address in use: the one set by hand, or this server's own HTTP port and base URL.</summary>
    public string PlaybackBaseUrl(IConfigurationManager server)
    {
        var network = server.GetNetworkConfiguration();
        return PlaybackAddress.Resolve(Configuration.PlaybackBaseUrl, network.InternalHttpPort, network.BaseUrl);
    }

    /// <summary>Builds and checks the Play URLs of this install.</summary>
    public PlayLinks PlayUrls(IConfigurationManager server) => new(PlaybackBaseUrl(server), Configuration.PlaySecret);

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html",
        },
    ];
}
