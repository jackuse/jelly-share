using Jellyfin.Plugin.JellyShare.Configuration;
using JellyShare.Core;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>
/// The Circle as this Home server's plugin knows it: its configuration, its Members, its folders and the clients
/// that reach the other Members. Registered once (PluginServices) and injected, so the plugin's lifecycle
/// (Plugin.Instance, which Jellyfin sets when it loads the plugin) is read here and nowhere else.
/// </summary>
public sealed class CircleContext
{
    private readonly IHttpClientFactory _http;
    private readonly IServerConfigurationManager _server;

    public CircleContext(IHttpClientFactory http, IServerConfigurationManager server)
    {
        _http = http;
        _server = server;
    }

    private static Plugin Plugin => Plugin.Instance ?? throw new InvalidOperationException("Jelly Share is not loaded");

    public PluginConfiguration Configuration => Plugin.Configuration;

    public void SaveConfiguration() => Plugin.SaveConfiguration();

    /// <summary>The plugin's data folder: Copy index, Circle state, cached markers.</summary>
    public string DataFolder => Plugin.DataFolderPath;

    /// <summary>Folder holding the Circle libraries (one sub-folder per library).</summary>
    public string CircleRoot => Path.Combine(DataFolder, "circle");

    /// <summary>Whether an item's path is a Remote title (or a Circle library folder).</summary>
    public bool IsRemote(string? path) => StrmFolder.IsInside(CircleRoot, path);

    /// <summary>The Members as configured, with their tokens.</summary>
    public IReadOnlyList<Member> Members() =>
        Configuration.Members.Select(m => new Member(m.Name, Member.Address(m.BaseUrl), m.Token)).ToList();

    /// <summary>A client for the other Members' Home servers, as this install's device.</summary>
    public MemberClient Client() => new(_http.CreateClient(), Configuration.DeviceId);

    /// <summary>Every Remote title's Copies, as the last Sync wrote them.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Copy>> Copies() => CopyIndex.Load(DataFolder);

    public CircleState State() => CircleState.Load(DataFolder);

    /// <summary>The playback address in use: the one set by hand, or this server's own HTTP port and base URL.</summary>
    public string PlaybackBaseUrl()
    {
        var network = _server.GetNetworkConfiguration();
        return PlaybackAddress.Resolve(Configuration.PlaybackBaseUrl, network.InternalHttpPort, network.BaseUrl);
    }

    /// <summary>Builds and checks the Play URLs of this install.</summary>
    public PlayLinks PlayLinks() => new(PlaybackBaseUrl(), Configuration.PlaySecret);
}
