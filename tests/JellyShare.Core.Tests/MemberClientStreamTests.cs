using System.Net;
using System.Text;
using System.Text.Json;
using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>How MemberClient opens a Copy's stream on the owner's Home server, honouring the Circle bitrate cap.</summary>
public class MemberClientStreamTests
{
    private sealed class Owner(long cap, bool directOk, HttpStatusCode infoStatus = HttpStatusCode.OK, HttpStatusCode streamStatus = HttpStatusCode.PartialContent, string? sources = null)
        : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct));
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Users/Me", StringComparison.Ordinal))
            {
                return Json("{\"Id\":\"cu\",\"Policy\":{\"RemoteClientBitrateLimit\":" + cap + "}}");
            }

            if (path.EndsWith("/PlaybackInfo", StringComparison.Ordinal))
            {
                return infoStatus != HttpStatusCode.OK
                    ? new HttpResponseMessage(infoStatus)
                    : Json(sources is not null
                        ? "{\"MediaSources\":" + sources + ",\"PlaySessionId\":\"ps\"}"
                        : directOk
                        ? """{"MediaSources":[{"Id":"ms1","SupportsDirectStream":true,"SupportsDirectPlay":true}],"PlaySessionId":"ps"}"""
                        : """{"MediaSources":[{"Id":"ms1","SupportsDirectStream":false,"SupportsDirectPlay":false,"TranscodingUrl":"/videos/i1/master.m3u8?MediaSourceId=ms1&VideoBitrate=900000"}],"PlaySessionId":"ps"}""");
            }

            if (path.EndsWith("/master.m3u8", StringComparison.Ordinal))
            {
                return Text("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900000\nmain.m3u8?MediaSourceId=ms1&VideoBitrate=900000\n");
            }

            if (path.EndsWith("/main.m3u8", StringComparison.Ordinal))
            {
                return Text("#EXTM3U\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXTINF:3.0,\nhls1/main/0.ts?DeviceId=d&ApiKey=tok&runtimeTicks=0\n#EXTINF:3.0,\nhls1/main/1.ts?api_key=tok\n#EXT-X-ENDLIST\n");
            }

            var res = new HttpResponseMessage(streamStatus) { Content = new ByteArrayContent([1, 2, 3]) };
            res.Content.Headers.ContentType = new("video/x-matroska");
            return res;
        }

        private static HttpResponseMessage Text(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/vnd.apple.mpegurl") };

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static readonly Member Paul = new("paul", new Uri("http://paul:8096/"), "tok");

    private static Task<CopyOpen> Open(Owner owner, string? range = "bytes=0-") =>
        new MemberClient(new HttpClient(owner), "dev").OpenAsync(Paul, "i1", range, CancellationToken.None);

    [Fact]
    public async Task Of_several_versions_the_first_that_fits_under_the_cap_is_streamed_raw()
    {
        // Jellyfin lists the best version first; over the cap it would be transcoded while a smaller one plays as is.
        var owner = new Owner(cap: 2_000_000, directOk: false, sources: """
            [{"Id":"ms4k","SupportsDirectStream":false,"SupportsDirectPlay":false,"TranscodingUrl":"/videos/i1/master.m3u8?MediaSourceId=ms4k"},
             {"Id":"ms360","SupportsDirectStream":true,"SupportsDirectPlay":true}]
            """);

        var opened = Assert.IsType<CopyOpen.Opened>(await Open(owner));

        await using var stream = opened.Stream;
        Assert.Contains("mediaSourceId=ms360", owner.Requests[^1].RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Under_the_cap_the_raw_file_is_streamed_with_the_range()
    {
        var owner = new Owner(cap: 0, directOk: true);

        var opened = Assert.IsType<CopyOpen.Opened>(await Open(owner));

        await using var stream = opened.Stream;
        Assert.Equal(206, stream.StatusCode);
        var get = owner.Requests[^1];
        Assert.Equal("/Videos/i1/stream", get.RequestUri!.AbsolutePath);
        Assert.Contains("static=true", get.RequestUri.Query, StringComparison.Ordinal);
        Assert.Contains("mediaSourceId=ms1", get.RequestUri.Query, StringComparison.Ordinal);
        Assert.Contains("ApiKey=tok", get.RequestUri.Query, StringComparison.Ordinal);
        Assert.Equal("bytes=0-", get.Headers.Range!.ToString());
    }

    [Fact]
    public async Task The_owners_cap_is_asked_for_in_playback_info()
    {
        var owner = new Owner(cap: 8_000_000, directOk: true);

        await Open(owner);

        var info = owner.Bodies[owner.Requests.FindIndex(r => r.RequestUri!.AbsolutePath.EndsWith("/PlaybackInfo", StringComparison.Ordinal))];
        Assert.Equal(8_000_000, JsonDocument.Parse(info).RootElement.GetProperty("MaxStreamingBitrate").GetInt64());
        // Subtitles are copied at Sync or travel inside the raw file: the owner must never burn one in,
        // which it does for any subtitle it picks by default that the profile does not handle.
        var subtitleProfiles = JsonDocument.Parse(info).RootElement.GetProperty("DeviceProfile").GetProperty("SubtitleProfiles")
            .EnumerateArray().Select(p => (p.GetProperty("Format").GetString(), p.GetProperty("Method").GetString())).ToList();
        Assert.Contains(("subrip", "External"), subtitleProfiles);
        Assert.Contains(("pgssub", "Embed"), subtitleProfiles);
    }

    [Fact]
    public async Task No_subtitle_is_asked_for_so_the_owner_burns_none_in()
    {
        // Left out, the owner picks its default subtitle and, over the cap, burns a PGS one into the transcode, although
        // the viewer's server handles subtitles itself. Jellyfin only takes the -1 together with the file's id
        // (MediaInfoHelper.SetDeviceSpecificData), and that id is only known from a first answer: over the cap, the
        // transcode is asked again for the file picked, and that answer's playlist is followed.
        var owner = new Owner(cap: 1_000_000, directOk: false);

        Assert.IsType<CopyOpen.Hls>(await Open(owner));

        var infos = owner.Requests.Select((r, i) => (r, i)).Where(x => x.r.RequestUri!.AbsolutePath.EndsWith("/PlaybackInfo", StringComparison.Ordinal))
            .Select(x => JsonDocument.Parse(owner.Bodies[x.i]).RootElement).ToList();
        Assert.Equal(2, infos.Count);
        Assert.Equal(("ms1", -1), (infos[^1].GetProperty("MediaSourceId").GetString(), infos[^1].GetProperty("SubtitleStreamIndex").GetInt32()));
    }

    [Fact]
    public async Task A_chosen_version_is_asked_for_once_with_no_subtitle()
    {
        var owner = new Owner(cap: 1_000_000, directOk: false);

        await new MemberClient(new HttpClient(owner), "dev").OpenAsync(Paul, "i1", null, CancellationToken.None, mediaSourceId: "ms1");

        var info = Assert.Single(owner.Requests.Select((r, i) => (r, i)), x => x.r.RequestUri!.AbsolutePath.EndsWith("/PlaybackInfo", StringComparison.Ordinal));
        var body = JsonDocument.Parse(owner.Bodies[info.i]).RootElement;
        Assert.Equal(("ms1", -1), (body.GetProperty("MediaSourceId").GetString(), body.GetProperty("SubtitleStreamIndex").GetInt32()));
    }

    [Fact]
    public async Task Without_a_cap_no_bitrate_limit_reaches_the_owner()
    {
        // Jellyfin's DeviceProfile defaults MaxStreamingBitrate and MaxStaticBitrate to 8 Mbit/s: left out,
        // the owner transcodes every file above that even though the Circle account has no cap.
        var owner = new Owner(cap: 0, directOk: true);

        await Open(owner);

        var info = JsonDocument.Parse(owner.Bodies[owner.Requests.FindIndex(r => r.RequestUri!.AbsolutePath.EndsWith("/PlaybackInfo", StringComparison.Ordinal))]).RootElement;
        Assert.True(info.GetProperty("MaxStreamingBitrate").GetInt64() >= 1_000_000_000);
        var profile = info.GetProperty("DeviceProfile");
        Assert.True(profile.GetProperty("MaxStreamingBitrate").GetInt64() >= 1_000_000_000);
        Assert.True(profile.GetProperty("MaxStaticBitrate").GetInt64() >= 1_000_000_000);
    }

    [Fact]
    public async Task Over_the_cap_the_owners_hls_variant_playlist_is_returned()
    {
        var owner = new Owner(cap: 1_000_000, directOk: false);

        var hls = Assert.IsType<CopyOpen.Hls>(await Open(owner));

        // Each segment line becomes a path on the owner's server, without the Circle account token.
        Assert.Equal(
            ["videos/i1/hls1/main/0.ts?DeviceId=d&runtimeTicks=0", "videos/i1/hls1/main/1.ts"],
            hls.Playlist.Split('\n').Where(l => l.Length > 0 && !l.StartsWith('#')));
        Assert.Contains("#EXT-X-ENDLIST", hls.Playlist, StringComparison.Ordinal);
        Assert.Contains(owner.Requests, r => r.RequestUri!.AbsolutePath == "/videos/i1/master.m3u8" && r.RequestUri.Query.Contains("ApiKey=tok", StringComparison.Ordinal));
        var info = owner.Bodies[owner.Requests.FindIndex(r => r.RequestUri!.AbsolutePath.EndsWith("/PlaybackInfo", StringComparison.Ordinal))];
        Assert.Contains("\"Protocol\":\"hls\"", info, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_segment_is_opened_with_the_token_and_range_added_server_side()
    {
        var owner = new Owner(cap: 0, directOk: true);

        var opened = Assert.IsType<CopyOpen.Opened>(await new MemberClient(new HttpClient(owner), "dev")
            .OpenSegmentAsync(Paul, "videos/i1/hls1/main/0.ts?DeviceId=d", "bytes=0-", CancellationToken.None));

        await using var stream = opened.Stream;
        var get = owner.Requests[^1];
        Assert.Equal("/videos/i1/hls1/main/0.ts", get.RequestUri!.AbsolutePath);
        Assert.Contains("DeviceId=d", get.RequestUri.Query, StringComparison.Ordinal);
        Assert.Contains("ApiKey=tok", get.RequestUri.Query, StringComparison.Ordinal);
        Assert.Equal("bytes=0-", get.Headers.Range!.ToString());
    }

    [Theory]
    [InlineData("videos/i1/hls1/main/0.ts?DeviceId=d", "i1", true)]
    [InlineData("videos/8458debd-00f1-049e-1ccf-234abf3f823b/hls1/main/0.ts", "8458debd00f1049e1ccf234abf3f823b", true)] // the dashed form of the id
    [InlineData("videos/OTHER/hls1/main/0.ts", "i1", false)] // another item
    [InlineData("Users/Me", "i1", false)] // not a video path at all
    [InlineData("videos/i1/../../Users/Me", "i1", false)] // escapes the item
    [InlineData("videos/i1/%2e%2e/%2e%2e/Users/Me", "i1", false)] // the same, escaped
    [InlineData("videos/i1\\..\\..\\Users/Me", "i1", false)]
    public void A_segment_belongs_to_an_item_only_under_its_video_path(string segment, string itemId, bool belongs) =>
        Assert.Equal(belongs, new MemberClient(new HttpClient(), "dev").IsSegmentOf(segment, itemId));

    [Fact]
    public async Task Refused_playback_info_is_revoked()
    {
        var unavailable = Assert.IsType<CopyOpen.Unavailable>(await Open(new Owner(0, true, infoStatus: HttpStatusCode.Unauthorized)));
        Assert.Equal(MemberStatus.Revoked, unavailable.Status);
    }

    [Fact]
    public async Task Failing_stream_is_offline()
    {
        var unavailable = Assert.IsType<CopyOpen.Unavailable>(await Open(new Owner(0, true, streamStatus: HttpStatusCode.InternalServerError)));
        Assert.Equal(MemberStatus.Offline, unavailable.Status);
    }

    [Fact]
    public async Task A_chosen_version_is_asked_for_and_streamed_even_when_another_fits_better()
    {
        var owner = new Owner(cap: 2_000_000, directOk: false, sources: """
            [{"Id":"ms360","SupportsDirectStream":true,"SupportsDirectPlay":true},
             {"Id":"ms4k","SupportsDirectStream":false,"SupportsDirectPlay":false,"TranscodingUrl":"/videos/i1/master.m3u8?MediaSourceId=ms4k"}]
            """);

        var hls = await new MemberClient(new HttpClient(owner), "dev").OpenAsync(Paul, "i1", null, CancellationToken.None, mediaSourceId: "ms4k");

        Assert.IsType<CopyOpen.Hls>(hls);
        Assert.Contains("\"MediaSourceId\":\"ms4k\"", owner.Bodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_chosen_version_the_owner_no_longer_has_is_unavailable()
    {
        var owner = new Owner(cap: 0, directOk: true);

        var open = await new MemberClient(new HttpClient(owner), "dev").OpenAsync(Paul, "i1", null, CancellationToken.None, mediaSourceId: "gone");

        Assert.IsType<CopyOpen.Unavailable>(open);
    }
}
