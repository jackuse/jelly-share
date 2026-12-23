using System.Net;
using System.Text;
using System.Text.Json;
using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>What a Remote title's file holds (tracks, runtime, chapters), read from its owner so it shows before anyone plays it.</summary>
public class CircleMediaTests
{
    private const string Key = "movie-tmdb-1";
    private static readonly Member Paul = new("paul", new Uri("http://paul:8096/"), "tp");
    private static readonly Member Lea = new("lea", new Uri("http://lea:8096/"), "tl");
    private static readonly OwnerMedia Film = new(true, "{}", [new Chapter(0, "Opening")]);

    private sealed class FakeOwners : IMediaReader
    {
        public Dictionary<string, OwnerMedia> Answers { get; } = [];

        public List<string> Calls { get; } = [];

        public Task<OwnerMedia?> ReadMediaAsync(Member member, string itemId, CancellationToken ct, string? mediaSourceId = null)
        {
            Calls.Add($"{member.Name}/{itemId}/{mediaSourceId}");
            return Task.FromResult(Answers.GetValueOrDefault(member.Name));
        }
    }

    private readonly FakeOwners _owners = new();
    private DateTimeOffset _now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static Dictionary<string, IReadOnlyList<Copy>> Index => new() { [Key] = [new Copy("lea", "l1"), new Copy("paul", "p1")] };

    private Task<OwnerMedia?> Fetch(CircleMedia media, string query = "?s=secret") =>
        media.FetchAsync("http://localhost:8096/JellyShare/Play/" + Key + query, Index, [Paul, Lea], CancellationToken.None);

    private CircleMedia Media() => new(_owners, () => _now);

    [Fact]
    public async Task It_comes_from_the_copy_that_plays_first()
    {
        _owners.Answers["lea"] = Film;
        _owners.Answers["paul"] = Film with { Raw = false };

        Assert.Same(Film, await Fetch(Media()));
        Assert.Equal(["lea/l1/"], _owners.Calls);
    }

    [Fact]
    public async Task An_owner_who_does_not_answer_is_left_alone_for_a_while_so_a_scan_is_not_held_up()
    {
        _owners.Answers["paul"] = Film;
        var media = Media();

        Assert.Same(Film, await Fetch(media));
        Assert.Same(Film, await Fetch(media));
        Assert.Equal(["lea/l1/", "paul/p1/", "paul/p1/"], _owners.Calls);

        _now += TimeSpan.FromMinutes(6);
        await Fetch(media);
        Assert.Equal("lea/l1/", _owners.Calls[3]);
    }

    [Fact]
    public async Task A_version_is_described_by_its_own_file_only()
    {
        _owners.Answers["lea"] = Film;

        Assert.Null(await Fetch(Media(), "?s=secret&c=paul&i=p1&v=p4k"));
        Assert.Equal(["paul/p1/p4k"], _owners.Calls);
    }

    [Fact]
    public async Task A_url_that_is_no_Remote_title_asks_nobody()
    {
        Assert.Null(await Media().FetchAsync("http://elsewhere/film.mkv", Index, [Paul, Lea], CancellationToken.None));
        Assert.Empty(_owners.Calls);
    }

    private sealed class Server(string source, HttpStatusCode itemStatus = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var (status, body) = path switch
            {
                "/Users/Me" => (HttpStatusCode.OK, """{"Id":"cu","Policy":{"RemoteClientBitrateLimit":0}}"""),
                "/Items/i1/PlaybackInfo" => (HttpStatusCode.OK, """{"MediaSources":[""" + source + "]}"),
                "/Items/ms1" => (itemStatus, """{"Id":"ms1","Chapters":[{"StartPositionTicks":0,"Name":"Opening"},{"StartPositionTicks":50}]}"""),
                _ => (HttpStatusCode.NotFound, "{}"),
            };
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static Task<OwnerMedia?> Read(string source, HttpStatusCode itemStatus = HttpStatusCode.OK) =>
        new MemberClient(new HttpClient(new Server(source, itemStatus)), "dev").ReadMediaAsync(Paul, "i1", CancellationToken.None);

    private const string Raw = """{"Id":"ms1","SupportsDirectStream":true,"SupportsDirectPlay":true,"Container":"mkv","RunTimeTicks":100,"MediaStreams":[{"Type":"Audio","Language":"fra","Index":1}]}""";

    [Fact]
    public async Task The_owner_describes_the_file_in_Jellyfins_own_terms_with_its_chapters()
    {
        var media = await Read(Raw);

        Assert.True(media!.Raw);
        Assert.Equal([new Chapter(0, "Opening"), new Chapter(50, null)], media.Chapters);
        using var source = JsonDocument.Parse(media.SourceJson);
        Assert.Equal("mkv", source.RootElement.GetProperty("Container").GetString());
        Assert.Equal("fra", source.RootElement.GetProperty("MediaStreams")[0].GetProperty("Language").GetString());
    }

    [Fact]
    public async Task Over_the_cap_the_file_is_not_what_will_play() =>
        Assert.False((await Read("""{"Id":"ms1","SupportsDirectStream":false,"SupportsDirectPlay":false,"TranscodingUrl":"/x"}"""))!.Raw);

    [Fact]
    public async Task Tracks_are_kept_when_only_the_chapters_cannot_be_read() =>
        Assert.Empty((await Read(Raw, HttpStatusCode.InternalServerError))!.Chapters);
}
