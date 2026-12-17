using Jellyfin.Plugin.JellyShare.Configuration;
using MediaBrowser.Common.Configuration;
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
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Jelly Share";

    public override Guid Id => Guid.Parse("6b7f4a52-6d2c-4a8e-9d51-3c1f0e7b2a90");

    public override string Description => "Share Jellyfin catalogs inside a small Circle of friends, without copying files.";

    /// <summary>Folder holding the Circle libraries (one sub-folder per library).</summary>
    public string CircleRoot => Path.Combine(DataFolderPath, "circle");

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html",
        },
    ];
}
