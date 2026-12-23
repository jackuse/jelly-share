using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>Registers the plugin's services that Jellyfin only finds through dependency injection.</summary>
public sealed class PluginServices : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<CircleContext>();
        serviceCollection.AddSingleton<CircleAccounts>();
        serviceCollection.AddSingleton<DescribedTitles>();
        serviceCollection.AddSingleton<JellyfinHomeServer>();
        serviceCollection.AddSingleton<MediaBrowser.Controller.MediaSegments.IMediaSegmentProvider, CircleSegmentProvider>();
        serviceCollection.Configure<MvcOptions>(options => options.Filters.Add<AndroidPhoneFilter>());
    }
}
