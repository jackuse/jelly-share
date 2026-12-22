using System.Net;
using System.Text;
using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

public class MemberClientTests
{
    private sealed class FakeServer : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            var path = request.RequestUri!.PathAndQuery;
            string json = path switch
            {
                _ when path.StartsWith("/jf/Users/Me", StringComparison.Ordinal) => """{"Id":"u1","Policy":{"RemoteClientBitrateLimit":8000000}}""",
                _ when path.Contains("includeItemTypes=Series", StringComparison.Ordinal) =>
                    """{"Items":[{"Id":"s1","Name":"The Bear","Type":"Series","ProductionYear":2022,"ProviderIds":{"Tvdb":"403245"}}],"TotalRecordCount":1}""",
                _ when path.Contains("includeItemTypes=Movie,Episode", StringComparison.Ordinal) =>
                    """
                    {"Items":[
                      {"Id":"m1","Name":"Dune","Type":"Movie","ProductionYear":2024,"ProviderIds":{"Tmdb":"693134"},"LocationType":"FileSystem","RunTimeTicks":600000000,
                       "MediaStreams":[{"Type":"Video","Index":0,"Width":3840},{"Type":"Subtitle","Index":2,"Codec":"subrip","Language":"fra","IsExternal":true,"IsForced":true,"IsHearingImpaired":false},
                                       {"Type":"Subtitle","Index":3,"Codec":"subrip","Language":"eng","IsExternal":false}]},
                      {"Id":"e1","Name":"System","Type":"Episode","SeriesId":"s1","SeriesName":"The Bear","ParentIndexNumber":1,"IndexNumber":1,"ProviderIds":{},"LocationType":"FileSystem"},
                      {"Id":"e3","Name":"Two in one","Type":"Episode","SeriesId":"s1","SeriesName":"The Bear","ParentIndexNumber":1,"IndexNumber":3,"IndexNumberEnd":4,"ProviderIds":{},"LocationType":"FileSystem","MediaSourceCount":2},
                      {"Id":"e2","Name":"Missing","Type":"Episode","SeriesId":"s1","ParentIndexNumber":1,"IndexNumber":2,"LocationType":"Virtual"}
                    ],"TotalRecordCount":3}
                    """,
                _ when path.Contains("ids=e3", StringComparison.Ordinal) && path.Contains("fields=MediaSources", StringComparison.Ordinal) =>
                    """{"Items":[{"Id":"e3","MediaSources":[{"Id":"e3","MediaStreams":[{"Type":"Audio","Index":0},{"Type":"Video","Index":1,"Width":1280}]},{"Id":"e3b","MediaStreams":[]}]}],"TotalRecordCount":1}""",
                _ when path.StartsWith("/jf/Videos/m1/m1/Subtitles/2/Stream.srt", StringComparison.Ordinal) => "1\n00:00:01,000 --> 00:00:02,000\nBonjour\n",
                _ when path.StartsWith("/jf/MediaSegments/m1", StringComparison.Ordinal) =>
                    """{"Items":[{"Id":"x","ItemId":"m1","Type":"Intro","StartTicks":10000000,"EndTicks":600000000},{"Id":"y","ItemId":"m1","Type":"Outro","StartTicks":30000000000,"EndTicks":31000000000}],"TotalRecordCount":2}""",
                _ when path.StartsWith("/jf/Users/AuthenticateByName", StringComparison.Ordinal) =>
                    """{"AccessToken":"tok","User":{"Id":"u1"}}""",
                _ => throw new InvalidOperationException("unexpected " + path),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    [Theory]
    [InlineData("http://paul.tailnet:8096", "http://paul.tailnet:8096/")]
    [InlineData("http://paul.tailnet:8096/", "http://paul.tailnet:8096/")]
    [InlineData("  https://jf.example.org/jellyfin ", "https://jf.example.org/jellyfin/")]
    public void A_Member_address_always_ends_with_a_slash_so_relative_paths_stay_under_it(string typed, string expected) =>
        Assert.Equal(new Uri(expected), Member.Address(typed));

    [Theory]
    [InlineData("paul.tailnet:8096")]
    [InlineData("ftp://paul.tailnet/")]
    [InlineData("")]
    [InlineData(null)]
    public void A_typed_address_must_be_an_http_URL(string? typed) =>
        Assert.False(Member.TryAddress(typed, out _));

    [Fact]
    public void A_typed_http_address_is_accepted_with_its_slash() =>
        Assert.True(Member.TryAddress(" http://paul.tailnet:8096 ", out var a) && a.OriginalString == "http://paul.tailnet:8096/");

    [Fact]
    public async Task Reads_movies_and_episodes_with_series_ids_and_skips_missing_episodes()
    {
        var server = new FakeServer();
        var client = new MemberClient(new HttpClient(server), "dev1");

        var catalog = await client.GetCatalogAsync(new Uri("http://paul:8096/jf/"), "tok", CancellationToken.None);

        Assert.Equal(3, catalog.Count);
        Assert.Equal(["movie-tmdb-693134"], TitleKeys.All(catalog[0].Title));
        var ep = catalog[1].Title;
        Assert.Equal(("The Bear", 2022, 1, 1), (ep.SeriesName, ep.SeriesYear, ep.Season, ep.Episode));
        Assert.Equal((3, 4), (catalog[2].Title.Episode, catalog[2].Title.EpisodeEnd));
        // The file's own streams and runtime sum it up; external subtitles are handled apart.
        Assert.Equal("600000000|Video:|Subtitle:subrip:eng", catalog[0].Media);
        Assert.Null(catalog[1].Media);
        Assert.Equal("episode-tvdb-403245-s01e01", TitleKeys.Primary(ep));
        Assert.All(server.Requests, r => Assert.Contains("Token=\"tok\"", r.Headers.Authorization!.Parameter, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Catalog_lists_only_external_subtitles_and_they_can_be_downloaded()
    {
        var client = new MemberClient(new HttpClient(new FakeServer()), "dev1");
        var paul = new Member("paul", new Uri("http://paul:8096/jf/"), "tok");

        var read = Assert.IsType<CatalogResult.Read>(await client.ReadAsync(paul, CancellationToken.None));
        var sub = Assert.Single(read.Entries[0].Subtitles!);

        Assert.Equal(new ExternalSubtitle(2, "subrip", "fra", IsForced: true, IsHearingImpaired: false), sub);
        Assert.Equal("1\n00:00:01,000 --> 00:00:02,000\nBonjour\n", await client.ReadSubtitleAsync(paul, "m1", sub, CancellationToken.None));
    }

    [Fact]
    public async Task Catalog_read_carries_the_owners_bitrate_cap()
    {
        var client = new MemberClient(new HttpClient(new FakeServer()), "dev1");

        var read = Assert.IsType<CatalogResult.Read>(await client.ReadAsync(new Member("paul", new Uri("http://paul:8096/jf/"), "tok"), CancellationToken.None));

        Assert.Equal(8_000_000, read.BitrateCap);
    }

    [Fact]
    public async Task Authenticate_returns_token_and_user_id()
    {
        var client = new MemberClient(new HttpClient(new FakeServer()), "dev1");

        var session = await client.AuthenticateAsync(new Uri("http://paul:8096/jf/"), "circle-me", "pw", CancellationToken.None);

        Assert.Equal(new CircleSession("tok", "u1"), session);
    }

    [Fact]
    public async Task Markers_of_a_copy_are_read_from_its_owner()
    {
        var client = new MemberClient(new HttpClient(new FakeServer()), "dev1");
        var paul = new Member("paul", new Uri("http://paul:8096/jf/"), "tok");

        var read = Assert.IsType<MarkersResult.Read>(await client.ReadMarkersAsync(paul, "m1", CancellationToken.None));

        Assert.Equal([new Marker("Intro", 10_000_000, 600_000_000), new Marker("Outro", 30_000_000_000, 31_000_000_000)], read.Markers);
    }

    [Fact]
    public async Task Catalog_lists_each_file_of_a_title_with_its_width_fetching_them_only_for_titles_with_several()
    {
        var server = new FakeServer();
        var client = new MemberClient(new HttpClient(server), "dev1");

        var catalog = await client.GetCatalogAsync(new Uri("http://paul:8096/jf/"), "tok", CancellationToken.None);

        Assert.Equal([new SourceFile("m1", 3840)], catalog[0].Sources);
        Assert.Equal([new SourceFile("e1", null)], catalog[1].Sources);
        Assert.Equal([new SourceFile("e3", 1280), new SourceFile("e3b", null)], catalog[2].Sources);
        Assert.Single(server.Requests, r => r.RequestUri!.Query.Contains("fields=MediaSources", StringComparison.Ordinal));
        Assert.Contains(server.Requests, r => r.RequestUri!.Query.Contains("MediaSourceCount", StringComparison.Ordinal));
    }
}
