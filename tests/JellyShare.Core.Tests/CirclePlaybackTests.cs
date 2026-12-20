using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>Choosing a Copy at play time, through the CirclePlayback interface with in-memory Copy streams.</summary>
public class CirclePlaybackTests
{
    private sealed class FakeStreams : ICopyStreams
    {
        public Dictionary<string, Func<CopyOpen>> ByItem { get; } = new();

        public List<(string Member, string ItemId, string? Range)> Calls { get; } = [];

        public List<string?> SourceIds { get; } = [];

        public List<(string Member, string Path, string? Range)> PathCalls { get; } = [];

        public Task<CopyOpen> OpenAsync(Member member, string itemId, string? range, CancellationToken ct, string? mediaSourceId = null)
        {
            Calls.Add((member.Name, itemId, range));
            SourceIds.Add(mediaSourceId);
            return Task.FromResult(ByItem[itemId]());
        }

        public Task<CopyOpen> OpenPathAsync(Member member, string path, string? range, CancellationToken ct)
        {
            PathCalls.Add((member.Name, path, range));
            return Task.FromResult(Opened("segment"));
        }
    }

    private static readonly PlayLinks Links = new("http://localhost:8096/", "sec");

    private static readonly Member Paul = new("paul", new Uri("http://paul:8096/"), "tp");
    private static readonly Member Lea = new("lea", new Uri("http://lea:8096/"), "tl");

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<Copy>> Index = new Dictionary<string, IReadOnlyList<Copy>>
    {
        ["movie-tmdb-1"] = [new Copy("lea", "l1"), new Copy("paul", "p1")],
    };

    private static CopyOpen Opened(string body) =>
        new CopyOpen.Opened(new RemoteStream(200, new Dictionary<string, string> { ["Content-Type"] = "video/x-matroska" }, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body))));

    private static Task<PlaybackOutcome> Play(FakeStreams streams, string key, string? range = null, params Member[] members) =>
        new CirclePlayback(streams, Index, Links).OpenAsync(key, members.Length == 0 ? [Paul, Lea] : members, range, CancellationToken.None);

    private static Task<PlaybackOutcome> Segment(FakeStreams streams, string key, string member, string path) =>
        new CirclePlayback(streams, Index, Links).OpenSegmentAsync(key, member, path, [Paul, Lea], "bytes=0-", CancellationToken.None);

    private const string LeaPlaylist =
        "#EXTM3U\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXTINF:3.0,\nhls1/main/0.ts?DeviceId=d&ApiKey=tl&runtimeTicks=0\n#EXTINF:3.0,\nhls1/main/1.ts?DeviceId=d&ApiKey=tl&runtimeTicks=30000000\n#EXT-X-ENDLIST\n";

    [Fact]
    public async Task Over_the_cap_the_owners_playlist_is_rewritten_to_token_free_local_segment_urls()
    {
        var streams = new FakeStreams { ByItem = { ["l1"] = () => new CopyOpen.Hls(LeaPlaylist, new Uri("http://lea:8096/videos/l1/main.m3u8?x=1")) } };

        var playing = Assert.IsType<PlaybackOutcome.Playing>(await Play(streams, "movie-tmdb-1"));

        await using var stream = playing.Stream;
        Assert.Equal("application/vnd.apple.mpegurl", stream.Headers["Content-Type"]);
        var body = await new StreamReader(stream.Body).ReadToEndAsync();
        var segments = body.Split('\n').Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        Assert.Equal(2, segments.Count);
        Assert.Equal(
            // Keeps the segment's file name: ffmpeg's HLS reader only accepts segments with a known extension.
            "http://localhost:8096/JellyShare/Play/movie-tmdb-1/segment/0.ts?m=lea&p=" + Uri.EscapeDataString("videos/l1/hls1/main/0.ts?DeviceId=d&runtimeTicks=0") + "&s=sec",
            segments[0]);
        Assert.DoesNotContain("ApiKey", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#EXT-X-ENDLIST", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Segment_of_a_copy_is_relayed_from_its_owner()
    {
        var streams = new FakeStreams();

        Assert.IsType<PlaybackOutcome.Playing>(await Segment(streams, "movie-tmdb-1", "lea", "videos/l1/hls1/main/0.ts?DeviceId=d"));

        Assert.Equal([("lea", "videos/l1/hls1/main/0.ts?DeviceId=d", (string?)"bytes=0-")], streams.PathCalls);
    }

    [Theory]
    [InlineData("movie-tmdb-1", "lea", "videos/OTHER/hls1/main/0.ts")] // not this Copy's item
    [InlineData("movie-tmdb-1", "lea", "Users/Me")] // not a video path at all
    [InlineData("movie-tmdb-1", "lea", "videos/l1/../../Users/Me")] // escapes the item
    [InlineData("movie-tmdb-1", "stranger", "videos/l1/hls1/main/0.ts")] // not a Member holding a Copy
    [InlineData("movie-tmdb-404", "lea", "videos/l1/hls1/main/0.ts")] // unknown title
    public async Task Segment_requests_outside_the_titles_copies_are_refused(string key, string member, string path)
    {
        var streams = new FakeStreams();

        Assert.IsType<PlaybackOutcome.UnknownTitle>(await Segment(streams, key, member, path));

        Assert.Empty(streams.PathCalls);
    }

    [Fact]
    public async Task Segment_path_may_use_the_dashed_form_of_the_item_id()
    {
        var index = new Dictionary<string, IReadOnlyList<Copy>> { ["movie-tmdb-2"] = [new Copy("lea", "8458debd00f1049e1ccf234abf3f823b")] };
        var streams = new FakeStreams();

        var outcome = await new CirclePlayback(streams, index, Links)
            .OpenSegmentAsync("movie-tmdb-2", "lea", "videos/8458debd-00f1-049e-1ccf-234abf3f823b/hls1/main/0.ts", [Lea], null, CancellationToken.None);

        Assert.IsType<PlaybackOutcome.Playing>(outcome);
    }

    [Fact]
    public async Task Unknown_key_is_unknown_title() =>
        Assert.IsType<PlaybackOutcome.UnknownTitle>(await Play(new FakeStreams(), "movie-tmdb-404"));

    [Fact]
    public async Task First_available_copy_plays()
    {
        var streams = new FakeStreams { ByItem = { ["l1"] = () => Opened("lea"), ["p1"] = () => Opened("paul") } };

        var playing = Assert.IsType<PlaybackOutcome.Playing>(await Play(streams, "movie-tmdb-1"));

        Assert.Equal(new Copy("lea", "l1"), playing.Copy);
        Assert.Single(streams.Calls);
    }

    [Fact]
    public async Task Offline_copy_falls_back_to_the_next_one()
    {
        var streams = new FakeStreams
        {
            ByItem = { ["l1"] = () => new CopyOpen.Unavailable(MemberStatus.Offline, "connection refused"), ["p1"] = () => Opened("paul") },
        };

        var playing = Assert.IsType<PlaybackOutcome.Playing>(await Play(streams, "movie-tmdb-1"));

        Assert.Equal(new Copy("paul", "p1"), playing.Copy);
    }

    [Fact]
    public async Task No_copy_available_reports_every_reason()
    {
        var streams = new FakeStreams
        {
            ByItem =
            {
                ["l1"] = () => new CopyOpen.Unavailable(MemberStatus.Revoked, "401"),
                ["p1"] = () => new CopyOpen.Unavailable(MemberStatus.Offline, "timeout"),
            },
        };

        var none = Assert.IsType<PlaybackOutcome.NoCopyAvailable>(await Play(streams, "movie-tmdb-1"));

        Assert.Equal(["lea: Revoked (401)", "paul: Offline (timeout)"], none.Reasons);
    }

    [Fact]
    public async Task Copy_of_a_member_who_left_is_skipped()
    {
        var streams = new FakeStreams { ByItem = { ["p1"] = () => Opened("paul") } };

        var playing = Assert.IsType<PlaybackOutcome.Playing>(await Play(streams, "movie-tmdb-1", null, Paul));

        Assert.Equal("paul", playing.Copy.Member);
        Assert.DoesNotContain(streams.Calls, c => c.Member == "lea");
    }

    [Fact]
    public async Task Range_is_passed_to_the_copy()
    {
        var streams = new FakeStreams { ByItem = { ["l1"] = () => Opened("lea") } };

        await Play(streams, "movie-tmdb-1", "bytes=100-");

        Assert.Equal("bytes=100-", streams.Calls[0].Range);
    }

    private static Task<PlaybackOutcome> PlayVersion(FakeStreams streams, string key, VersionChoice choice) =>
        new CirclePlayback(streams, Index, Links).OpenAsync(key, [Paul, Lea], null, CancellationToken.None, choice);

    [Fact]
    public async Task A_chosen_version_plays_that_members_file()
    {
        var streams = new FakeStreams { ByItem = { ["l1"] = () => Opened("lea"), ["p1"] = () => Opened("paul") } };

        var playing = Assert.IsType<PlaybackOutcome.Playing>(await PlayVersion(streams, "movie-tmdb-1", new VersionChoice("paul", "p1", "ms2")));

        await using var _ = playing.Stream;
        Assert.Equal(new Copy("paul", "p1"), playing.Copy);
        Assert.Equal(["ms2"], streams.SourceIds);
    }

    [Fact]
    public async Task A_chosen_version_does_not_fall_back_to_another_member()
    {
        // The viewer picked this version on purpose: another file would not be what they chose.
        var streams = new FakeStreams { ByItem = { ["l1"] = () => Opened("lea"), ["p1"] = () => new CopyOpen.Unavailable(MemberStatus.Offline, "timeout") } };

        var none = Assert.IsType<PlaybackOutcome.NoCopyAvailable>(await PlayVersion(streams, "movie-tmdb-1", new VersionChoice("paul", "p1", "p1")));

        Assert.Equal(["paul: Offline (timeout)"], none.Reasons);
        Assert.Single(streams.Calls);
    }

    [Fact]
    public async Task A_version_of_an_item_that_is_not_a_copy_of_the_title_is_refused()
    {
        var streams = new FakeStreams();

        Assert.IsType<PlaybackOutcome.UnknownTitle>(await PlayVersion(streams, "movie-tmdb-1", new VersionChoice("paul", "other-item", "x")));
        Assert.Empty(streams.Calls);
    }
}
