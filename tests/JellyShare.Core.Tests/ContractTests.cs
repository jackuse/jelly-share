using System.Text.Json;
using System.Web;
using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>
/// HTTP contract: MemberClient, and CirclePlayback over it, against the answers a real Jellyfin gave to the very calls
/// MemberClient makes, one folder per Jellyfin version under Contract/ (recorded by <see cref="ContractRecorder"/>).
/// A Jellyfin upgrade that renames or drops a field the plugin reads fails here once its answers are recorded; a call
/// the plugin makes that was not recorded fails as well. The owner's media is fixed by tests/integration/playback.sh
/// and tests/contract/prepare.py, so what the plugin must read from them does not depend on the version.
/// </summary>
public sealed class ContractTests
{
    public static TheoryData<string> Versions()
    {
        var data = new TheoryData<string>();
        foreach (var dir in Directory.GetDirectories(ContractAnswers.Root()).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(dir));
        }

        return data;
    }

    private static readonly Member Carol = new("carol", new Uri("http://carol:8096/"), ContractAnswers.Token);

    private const string Password = "spike-pass"; // the test environment's, in the login request the recording hashed

    private sealed record Owner(ContractAnswers.Replay Replay, MemberClient Client, IReadOnlyDictionary<string, string> Ids);

    private static Owner In(string version, string scene)
    {
        var replay = new ContractAnswers.Replay(version, scene);
        return new Owner(replay, new MemberClient(new HttpClient(replay), "jellyshare-contract"), ContractAnswers.Replay.Ids(version));
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task The_address_check_finds_a_jellyfin(string version)
    {
        var owner = In(version, "member");

        var probe = await owner.Client.ProbeAsync(Carol.BaseUrl, CancellationToken.None);

        Assert.Equal((true, owner.Ids["Server"]), (probe.Answers, probe.Version));
        Assert.Empty(owner.Replay.Missing);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Logging_in_gives_the_circle_account_token_and_id(string version)
    {
        var owner = In(version, "member");

        var session = await owner.Client.AuthenticateAsync(Carol.BaseUrl, "circle-contract", Password, CancellationToken.None);

        Assert.Equal(ContractAnswers.Token, session.Token);
        Assert.Matches("^[0-9a-f]{32}$", session.UserId);
        Assert.Empty(owner.Replay.Missing);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task The_catalog_lists_every_title_with_what_names_and_probes_them(string version)
    {
        var owner = In(version, "member");

        var read = Assert.IsType<CatalogResult.Read>(await owner.Client.ReadAsync(Carol, CancellationToken.None));

        Assert.Empty(owner.Replay.Missing);
        Assert.Null(read.BitrateCap); // the Circle account has no cap
        var movie = Assert.Single(read.Entries, e => e.ItemId == owner.Ids["Movie"]);
        Assert.Equal(("Tears of Steel", 2012, "133701"), (movie.Title.Name, movie.Title.Year, movie.Title.ProviderIds["Tmdb"]));
        Assert.EndsWith("|Video:h264|Audio:aac:eng|Audio:aac:fra|Subtitle:pgssub:eng|Subtitle:subrip:fra", movie.Media, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"^[1-9]\d*\|", movie.Media); // the runtime comes first

        var episodes = read.Entries.Where(e => e.Title.Kind == TitleKind.Episode).OrderBy(e => (e.Title.Season, e.Title.Episode)).ToList();
        Assert.Equal([(0, 1, (int?)null), (1, 1, 2), (1, 3, null)], episodes.Select(e => (e.Title.Season!.Value, e.Title.Episode!.Value, e.Title.EpisodeEnd)));
        Assert.All(episodes, e => Assert.Equal(("Severance", "371980"), (e.Title.SeriesName, e.Title.SeriesProviderIds!["Tvdb"])));
        Assert.Contains(episodes, e => e.ItemId == owner.Ids["Episode3"]);

        // One title in two files: both files, and the external subtitle of the one listed.
        var versions = Assert.Single(read.Entries, e => e.ItemId == owner.Ids["Versions"]);
        Assert.Equal("424242", versions.Title.ProviderIds["Tmdb"]);
        Assert.Equal(2, versions.Sources!.Count);
        Assert.Contains(versions.Sources, s => s.Id == owner.Ids["SecondVersion"]);
        Assert.All(versions.Sources, s => Assert.NotNull(s.Width));
        Assert.Equal(("subrip", "fra"), (Assert.Single(versions.Subtitles!).Codec.ToLowerInvariant(), Assert.Single(versions.Subtitles!).Language));
        Assert.Equal(5, read.Entries.Count);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Under_the_cap_the_file_is_asked_as_is(string version)
    {
        var owner = In(version, "member");
        var movie = owner.Ids["Movie"];

        var opened = await owner.Client.OpenAsync(Carol, movie, "bytes=0-99", CancellationToken.None);

        await using var stream = Assert.IsType<CopyOpen.Opened>(opened).Stream;
        Assert.Empty(owner.Replay.Missing);
        Assert.Contains(owner.Replay.Asked, a => a.StartsWith($"/Videos/{movie}/stream?static=true&mediaSourceId=", StringComparison.Ordinal) && a.EndsWith($"&ApiKey={ContractAnswers.Token}", StringComparison.Ordinal));
        Assert.StartsWith("video/", stream.Headers["Content-Type"], StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task A_chosen_version_plays_that_file(string version)
    {
        var owner = In(version, "member");

        var opened = await owner.Client.OpenAsync(Carol, owner.Ids["Versions"], null, CancellationToken.None, owner.Ids["SecondVersion"]);

        await using var stream = Assert.IsType<CopyOpen.Opened>(opened).Stream;
        Assert.Empty(owner.Replay.Missing);
        Assert.Contains(owner.Replay.Asked, a => a.Contains($"mediaSourceId={owner.Ids["SecondVersion"]}&", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task An_external_subtitle_is_read_as_text(string version)
    {
        var owner = In(version, "member");
        var read = Assert.IsType<CatalogResult.Read>(await owner.Client.ReadAsync(Carol, CancellationToken.None));
        var versions = Assert.Single(read.Entries, e => e.ItemId == owner.Ids["Versions"]);

        var text = await owner.Client.ReadSubtitleAsync(Carol, versions.ItemId, Assert.Single(versions.Subtitles!), CancellationToken.None);

        Assert.Empty(owner.Replay.Missing);
        Assert.Contains("00:00:01,000 --> 00:00:03,000", text, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task The_intro_marker_is_read(string version)
    {
        var owner = In(version, "member");

        var read = await owner.Client.ReadMarkersAsync(Carol, owner.Ids["Episode3"], CancellationToken.None);

        Assert.Empty(owner.Replay.Missing);
        Assert.Equal([new Marker("Intro", 10_000_000, 30_000_000)], Assert.IsType<MarkersResult.Read>(read).Markers);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Over_the_cap_the_owner_transcode_burns_no_subtitle_and_its_segments_come_without_token(string version)
    {
        var owner = In(version, "capped");

        var hls = Assert.IsType<CopyOpen.Hls>(await owner.Client.OpenAsync(Carol, owner.Ids["Movie"], null, CancellationToken.None));

        Assert.Empty(owner.Replay.Missing);
        var segments = hls.Playlist.Split('\n').Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        Assert.NotEmpty(segments);
        Assert.All(segments, s => Assert.True(owner.Client.IsSegmentOf(s, owner.Ids["Movie"]), s));
        Assert.DoesNotContain(ContractAnswers.Token, hls.Playlist, StringComparison.Ordinal);

        // The master playlist followed names no subtitle stream: the owner burns none in (it would say SubtitleStreamIndex=3).
        var master = Assert.Single(owner.Replay.Asked, a => a.Contains("/master.m3u8", StringComparison.Ordinal));
        Assert.Null(HttpUtility.ParseQueryString(new Uri(Carol.BaseUrl, master).Query)["SubtitleStreamIndex"]);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Over_the_cap_the_viewer_plays_the_rewritten_playlist_and_its_first_segment_through_its_own_server(string version)
    {
        var owner = In(version, "capped");
        var index = new Dictionary<string, IReadOnlyList<Copy>> { ["movie-tmdb-133701"] = [new Copy("carol", owner.Ids["Movie"])] };
        var playback = new CirclePlayback(owner.Client, index, new PlayLinks("http://localhost:8096/", "sec"));

        var playing = Assert.IsType<PlaybackOutcome.Playing>(await playback.OpenAsync("movie-tmdb-133701", [Carol], null, CancellationToken.None));
        await using var _ = playing.Stream;
        var first = new StreamReader(playing.Stream.Body).ReadToEnd().Split('\n').First(l => l.Length > 0 && !l.StartsWith('#'));
        var query = HttpUtility.ParseQueryString(new Uri(first).Query);
        var segment = await playback.OpenSegmentAsync("movie-tmdb-133701", query["m"]!, query["p"]!, [Carol], null, CancellationToken.None);

        await using var relayed = Assert.IsType<PlaybackOutcome.Playing>(segment).Stream;
        Assert.Empty(owner.Replay.Missing);
        Assert.StartsWith("http://localhost:8096/JellyShare/Play/movie-tmdb-133701/segment/", first, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task A_refused_token_is_revoked(string version)
    {
        var owner = In(version, "revoked");

        var read = await owner.Client.ReadAsync(Carol, CancellationToken.None);

        Assert.Empty(owner.Replay.Missing);
        Assert.Equal("401 Unauthorized", Assert.IsType<CatalogResult.Revoked>(read).Reason);
    }
}
