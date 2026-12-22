using Jellyfin.Database.Implementations.Enums;
using JellyShare.Core;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model;
using MediaBrowser.Model.MediaSegments;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>
/// Gives Remote titles the intro and credits markers their owner has (Jellyfin's media segments, e.g. from the Intro
/// Skipper plugin), so clients offer "Skip intro". Jellyfin asks every 12 hours; CircleMarkers decides when an owner is
/// actually asked.
/// </summary>
public sealed class CircleSegmentProvider : IMediaSegmentProvider
{
    private readonly ILibraryManager _library;
    private readonly CircleContext _circle;
    private CircleMarkers? _markers;

    public CircleSegmentProvider(ILibraryManager library, CircleContext circle)
    {
        _library = library;
        _circle = circle;
    }

    public string Name => "Jelly Share";

    public ValueTask<bool> Supports(BaseItem item) =>
        ValueTask.FromResult(_circle.IsRemote(item.Path) && item.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<MediaSegmentDto>> GetMediaSegments(MediaSegmentGenerationRequest request, CancellationToken cancellationToken)
    {
        var existing = request.ExistingSegments?.ToList() ?? [];
        if (_library.GetItemById(request.ItemId) is not { Path: { } path } || !File.Exists(path))
        {
            return existing;
        }

        // A version's .strm (PlayLinks.Version) is an alternate of the title's item, which clients ask for markers:
        // asking its owner too would only double the calls.
        var url = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        if (ProbePlan.KeyOf(url) is not { } key || ProbePlan.ChoiceOf(url) is not null)
        {
            return existing;
        }

        _markers ??= new CircleMarkers(_circle.Client(), _circle.DataFolder);
        var found = await _markers.FetchAsync(key, _circle.Copies(), _circle.Members(), cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return existing; // nothing to ask now: the manager sees no change and keeps them
        }

        return found
            .Select(m => Enum.TryParse<MediaSegmentType>(m.Type, ignoreCase: true, out var type)
                ? new MediaSegmentDto { ItemId = request.ItemId, Type = type, StartTicks = m.StartTicks, EndTicks = m.EndTicks }
                : null)
            .OfType<MediaSegmentDto>()
            .ToList();
    }

    public Task CleanupExtractedData(Guid itemId, CancellationToken cancellationToken) => Task.CompletedTask;
}
