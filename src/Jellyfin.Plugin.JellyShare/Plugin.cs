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

    /// <summary>Set when Jellyfin loads the plugin. Read through CircleContext only.</summary>
    public static Plugin? Instance { get; private set; }

    public override string Name => "Jelly Share";

    public override Guid Id => Guid.Parse("6b7f4a52-6d2c-4a8e-9d51-3c1f0e7b2a90");

    public override string Description => "Share Jellyfin catalogs inside a small Circle of friends, without copying files.";

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html",
        },
        new PluginPageInfo // the page's French texts, fetched by the page itself
        {
            Name = "JellyShare.fr.json",
            EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.fr.json",
        },
    ];
}
