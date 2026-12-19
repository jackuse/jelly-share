using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>
/// HTTP contract: MemberClient against the answers a real Jellyfin gave, one folder per Jellyfin version under
/// Contract/ (recorded by tests/contract/record.py). A Jellyfin upgrade that renames or drops a field the plugin reads
/// fails here once its answers are recorded. The owner's media is fixed by tests/integration/playback.sh, so what the
/// plugin must read from them does not depend on the version.
/// </summary>
public sealed class ContractTests
{
    public static TheoryData<string> Versions()
    {
        var data = new TheoryData<string>();
        foreach (var dir in Directory.GetDirectories(ContractRoot()).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(dir));
        }

        return data;
    }

    private static string ContractRoot([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "Contract");

    /// <summary>Answers as the recorded owner did; PlaybackInfo answers as for a title under or over the cap.</summary>
    private sealed class RecordedOwner(string version, bool overCap) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public string File(string name) => System.IO.File.ReadAllText(Path.Combine(ContractRoot(), version, name));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.PathAndQuery;
            Asked.Add(url);
            var path = request.RequestUri.AbsolutePath;
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            string? body =
                path.EndsWith("/Users/AuthenticateByName", StringComparison.Ordinal) ? File("auth.json")
                : path.EndsWith("/Users/Me", StringComparison.Ordinal) ? File("me.json")
                : path.EndsWith("/Items", StringComparison.Ordinal) && query.Contains("includeItemTypes=Series", StringComparison.Ordinal) ? File("series.json")
                : path.EndsWith("/Items", StringComparison.Ordinal) ? File("items.json")
                : path.EndsWith("/PlaybackInfo", StringComparison.Ordinal) ? File(overCap ? "playback-transcode.json" : "playback-direct.json")
                : path.EndsWith("/master.m3u8", StringComparison.Ordinal) ? File("master.m3u8")
                : path.EndsWith(".m3u8", StringComparison.Ordinal) ? File("variant.m3u8")
                : path.EndsWith("/stream", StringComparison.Ordinal) ? "the file"
                : path.Contains("/MediaSegments/", StringComparison.Ordinal) ? File("segments.json")
                : null;
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static readonly Member Carol = new("carol", new Uri("http://carol:8096/"), "recorded-token");

    private static string Id(RecordedOwner owner, string name) => JsonDocument.Parse(owner.File("ids.json")).RootElement.GetProperty(name).GetString()!;

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Logging_in_gives_the_circle_account_token_and_id(string version)
    {
        var owner = new RecordedOwner(version, overCap: false);
        var session = await new MemberClient(new HttpClient(owner), "dev").AuthenticateAsync(Carol.BaseUrl, "circle-a", "pw", CancellationToken.None);

        Assert.Equal("recorded-token", session.Token);
        Assert.Equal(JsonDocument.Parse(owner.File("me.json")).RootElement.GetProperty("Id").GetString(), session.UserId);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task The_catalog_lists_the_movie_and_every_episode_with_what_names_and_probes_them(string version)
    {
        var owner = new RecordedOwner(version, overCap: false);

        var read = Assert.IsType<CatalogResult.Read>(await new MemberClient(new HttpClient(owner), "dev").ReadAsync(Carol, CancellationToken.None));

        Assert.Null(read.BitrateCap); // the Circle account has no cap
        var movie = Assert.Single(read.Entries, e => e.Title.Kind == TitleKind.Movie);
        Assert.Equal(("Tears of Steel", 2012, "133701", Id(owner, "Movie")), (movie.Title.Name, movie.Title.Year, movie.Title.ProviderIds["Tmdb"], movie.ItemId));
        Assert.EndsWith("|Video:h264|Audio:aac:eng|Audio:aac:fra|Subtitle:pgssub:eng|Subtitle:subrip:fra", movie.Media, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"^[1-9]\d*\|", movie.Media); // the runtime comes first

        var episodes = read.Entries.Where(e => e.Title.Kind == TitleKind.Episode).OrderBy(e => (e.Title.Season, e.Title.Episode)).ToList();
        Assert.Equal([(0, 1, (int?)null), (1, 1, 2), (1, 3, null)], episodes.Select(e => (e.Title.Season!.Value, e.Title.Episode!.Value, e.Title.EpisodeEnd)));
        Assert.All(episodes, e => Assert.Equal(("Severance", "371980"), (e.Title.SeriesName, e.Title.SeriesProviderIds!["Tvdb"])));
        Assert.Contains(episodes, e => e.ItemId == Id(owner, "Episode3"));
        Assert.Equal(4, read.Entries.Count);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Under_the_cap_the_file_is_asked_as_is(string version)
    {
        var owner = new RecordedOwner(version, overCap: false);
        var movie = Id(owner, "Movie");
        var source = JsonDocument.Parse(owner.File("playback-direct.json")).RootElement.GetProperty("MediaSources")[0].GetProperty("Id").GetString();

        var opened = await new MemberClient(new HttpClient(owner), "dev").OpenAsync(Carol, movie, null, CancellationToken.None);

        await using var stream = Assert.IsType<CopyOpen.Opened>(opened).Stream;
        Assert.Contains($"/Videos/{movie}/stream?static=true&mediaSourceId={source}&ApiKey=recorded-token", owner.Asked);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Over_the_cap_the_owner_transcode_playlist_is_followed(string version)
    {
        var owner = new RecordedOwner(version, overCap: true);

        var opened = await new MemberClient(new HttpClient(owner), "dev").OpenAsync(Carol, Id(owner, "Movie"), null, CancellationToken.None);

        var hls = Assert.IsType<CopyOpen.Hls>(opened);
        Assert.Contains("#EXTINF", hls.Playlist, StringComparison.Ordinal);
        Assert.Contains("ApiKey=recorded-token", hls.PlaylistUrl.Query, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task The_intro_marker_is_read(string version)
    {
        var owner = new RecordedOwner(version, overCap: false);

        var read = await new MemberClient(new HttpClient(owner), "dev").ReadMarkersAsync(Carol, Id(owner, "Episode3"), CancellationToken.None);

        Assert.Equal([new Marker("Intro", 10_000_000, 30_000_000)], Assert.IsType<MarkersResult.Read>(read).Markers);
    }
}
