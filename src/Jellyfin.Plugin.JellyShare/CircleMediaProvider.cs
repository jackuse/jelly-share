using System.Collections.Concurrent;
using System.Text.Json;
using Jellyfin.Extensions.Json;
using JellyShare.Core;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>The Remote titles CircleMediaProvider described since the last scan ended: CircleProbeTask reads their markers.</summary>
public sealed class DescribedTitles
{
    private readonly ConcurrentQueue<Guid> _ids = new();

    public void Add(Guid id) => _ids.Enqueue(id);

    public IReadOnlyList<Guid> Take()
    {
        var taken = new List<Guid>();
        while (_ids.TryDequeue(out var id))
        {
            taken.Add(id);
        }

        return taken;
    }
}

/// <summary>
/// Gives a Remote title its runtime, tracks and chapters while Jellyfin indexes it, from its owner's record of the file.
/// Without it they only show once the whole library scan is over and CircleProbeTask has probed the title, or once
/// someone plays it. It runs after Jellyfin's own probe provider, which clears a .strm's chapters at every refresh.
/// </summary>
public sealed class CircleMediaProvider : ICustomMetadataProvider<Movie>, ICustomMetadataProvider<Episode>, IHasItemChangeMonitor
{
    private readonly CircleContext _circle;
    private readonly DescribedTitles _described;
    private readonly IMediaStreamRepository _streams;
    private readonly IChapterManager _chapters;
    private readonly ILogger<CircleMediaProvider> _log;
    private readonly CircleMedia _media;
    private (DateTime Stamp, IReadOnlyDictionary<string, IReadOnlyList<Copy>> Copies)? _index;

    public CircleMediaProvider(CircleContext circle, DescribedTitles described, IMediaStreamRepository streams, IChapterManager chapters, ILogger<CircleMediaProvider> log)
    {
        _circle = circle;
        _described = described;
        _streams = streams;
        _chapters = chapters;
        _log = log;
        _media = new CircleMedia(new Owners(circle));
    }

    public string Name => "Jelly Share";

    /// <summary>A rewritten .strm makes Jellyfin's probe provider run again, and clear the chapters: run again after it.</summary>
    public bool HasChanged(BaseItem item, IDirectoryService directoryService) =>
        IsTitle(item) && directoryService.GetFile(item.Path) is { } file && item.HasChanged(file.LastWriteTimeUtc);

    public Task<ItemUpdateType> FetchAsync(Movie item, MetadataRefreshOptions options, CancellationToken cancellationToken) => DescribeAsync(item, options, cancellationToken);

    public Task<ItemUpdateType> FetchAsync(Episode item, MetadataRefreshOptions options, CancellationToken cancellationToken) => DescribeAsync(item, options, cancellationToken);

    private bool IsTitle(BaseItem item) =>
        _circle.IsRemote(item.Path) && item.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase);

    private async Task<ItemUpdateType> DescribeAsync(Video item, MetadataRefreshOptions options, CancellationToken ct)
    {
        if (!IsTitle(item) || !File.Exists(item.Path))
        {
            return ItemUpdateType.None;
        }

        try
        {
            var url = await File.ReadAllTextAsync(item.Path, ct).ConfigureAwait(false);
            if (await _media.FetchAsync(url, Copies(), _circle.Members(), ct).ConfigureAwait(false) is not { } media)
            {
                return ItemUpdateType.None; // nobody could say: CircleProbeTask probes it after the scan
            }

            // Over the owner's cap a transcode plays, with its own tracks: only a probe knows those. And when this refresh
            // just probed the stream itself, that is what plays.
            var filled = media.Raw && !options.EnableRemoteContentProbe && Fill(item, media, ct);
            if (media.Chapters.Count > 0)
            {
                _chapters.SaveChapters(item, media.Chapters.Select(c => new ChapterInfo { StartPositionTicks = c.StartTicks, Name = c.Name }).ToList());
            }

            return filled ? ItemUpdateType.MetadataImport : ItemUpdateType.None;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            _log.LogWarning(ex, "Jelly Share: could not describe {Path}; it is probed after the scan instead", item.Path);
            return ItemUpdateType.None;
        }
    }

    /// <summary>Sets what Jellyfin's own probe would (FFProbeVideoInfo.Fetch), keeping the subtitle files copied next to the .strm.</summary>
    private bool Fill(Video item, OwnerMedia media, CancellationToken ct)
    {
        var source = JsonSerializer.Deserialize<MediaSourceInfo>(media.SourceJson, JsonDefaults.Options);
        var own = source?.MediaStreams?.Where(s => !s.IsExternal).OrderBy(s => s.Index).ToList() ?? [];
        if (own.FirstOrDefault(s => s.Type == MediaStreamType.Video) is not { } video || source!.RunTimeTicks is null)
        {
            return false;
        }

        var streams = _streams.GetMediaStreams(new MediaStreamQuery { ItemId = item.Id }).Where(s => s.IsExternal).OrderBy(s => s.Index).Concat(own).ToList();
        for (var i = 0; i < streams.Count; i++)
        {
            streams[i].Index = i;
        }

        _streams.SaveMediaStreams(item.Id, streams, ct);
        if (item.RunTimeTicks is null or 0)
        {
            _described.Add(item.Id);
        }

        item.RunTimeTicks = source.RunTimeTicks;
        item.Container = source.Container;
        item.TotalBitrate = source.Bitrate;
        item.Width = video.Width ?? 0;
        item.Height = video.Height ?? 0;
        item.DefaultVideoStreamIndex = video.Index;
        item.HasSubtitles = streams.Any(s => s.Type == MediaStreamType.Subtitle);
        return true;
    }

    /// <summary>The Copy index, read again only when a Sync wrote it: a scan asks once per title.</summary>
    private IReadOnlyDictionary<string, IReadOnlyList<Copy>> Copies()
    {
        var stamp = CopyIndex.WrittenAt(_circle.DataFolder);
        if (_index is not { } index || index.Stamp != stamp)
        {
            _index = index = (stamp, _circle.Copies());
        }

        return index.Copies;
    }

    /// <summary>A fresh client per call, as elsewhere in the plugin: this provider lives as long as the server.</summary>
    private sealed class Owners(CircleContext circle) : IMediaReader
    {
        public Task<OwnerMedia?> ReadMediaAsync(Member member, string itemId, CancellationToken ct, string? mediaSourceId = null) =>
            circle.Client().ReadMediaAsync(member, itemId, ct, mediaSourceId);
    }
}
