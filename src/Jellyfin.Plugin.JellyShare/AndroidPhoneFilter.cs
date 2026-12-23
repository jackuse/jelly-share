using Jellyfin.Data.Enums;
using JellyShare.Core;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>
/// With the "Android phones" setting on, makes Jellyfin offer Remote titles to the Android phone app as HLS (see
/// <see cref="AndroidPhone"/>). It sits around Jellyfin's own PlaybackInfo action: with direct play turned off in the
/// request, Jellyfin picks the app's HLS profile by itself. Every other call goes through untouched.
/// </summary>
public sealed class AndroidPhoneFilter : IAsyncActionFilter
{
    private readonly CircleContext _circle;
    private readonly ILibraryManager _library;

    public AndroidPhoneFilter(CircleContext circle, ILibraryManager library)
    {
        _circle = circle;
        _library = library;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!Applies(context))
        {
            await next().ConfigureAwait(false);
            return;
        }

        context.ActionArguments["enableDirectPlay"] = false; // the query argument, which wins over the body
        var done = await next().ConfigureAwait(false);
        if (done.Result is ObjectResult { Value: PlaybackInfoResponse info })
        {
            foreach (var source in info.MediaSources.Where(s => s is { IsRemote: true, TranscodingUrl: not null, TranscodingSubProtocol: MediaStreamProtocol.hls }))
            {
                source.TranscodingUrl = AndroidPhone.AllowCopy(source.TranscodingUrl);
            }
        }
    }

    private bool Applies(ActionExecutingContext context) =>
        context.ActionDescriptor is ControllerActionDescriptor { ControllerName: "MediaInfo", ActionName: "GetPostedPlaybackInfo" }
        && AndroidPhone.Is(context.HttpContext.User.FindFirst("Jellyfin-Client")?.Value)
        && _circle.Configuration.AndroidPhoneHls
        && context.ActionArguments.TryGetValue("itemId", out var id) && id is Guid itemId
        && _circle.IsRemote(_library.GetItemById(itemId)?.Path);
}
