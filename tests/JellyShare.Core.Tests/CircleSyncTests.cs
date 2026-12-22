using System.Text.Json;
using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>Sync orchestration, through the CircleSync interface with an in-memory Catalog source.</summary>
public sealed class CircleSyncTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jellyshare-sync-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSource _source = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed class FakeSource : ICatalogSource
    {
        public Dictionary<string, CatalogResult> Answers { get; } = new();

        public Dictionary<(string ItemId, int Index), string?> SubtitleTexts { get; } = new();

        public List<(string Member, string ItemId, int Index)> SubtitleCalls { get; } = [];

        public Task<CatalogResult> ReadAsync(Member member, CancellationToken ct) => Task.FromResult(Answers[member.Name]);

        public Task<string?> ReadSubtitleAsync(Member member, string itemId, ExternalSubtitle subtitle, CancellationToken ct)
        {
            SubtitleCalls.Add((member.Name, itemId, subtitle.Index));
            return Task.FromResult(SubtitleTexts.GetValueOrDefault((itemId, subtitle.Index)));
        }
    }

    private static CatalogEntry WithSubs(CatalogEntry e, params ExternalSubtitle[] subs) => e with { Subtitles = subs };

    private static readonly ExternalSubtitle EnSrt = new(0, "subrip", "eng", IsForced: false, IsHearingImpaired: false);
    private static readonly ExternalSubtitle FrForced = new(1, "subrip", "fra", IsForced: true, IsHearingImpaired: false);

    private string[] Files(string ext) => Directory.Exists(Path.Combine(_dir, "circle"))
        ? Directory.GetFiles(Path.Combine(_dir, "circle"), "*" + ext, SearchOption.AllDirectories).Select(f => Path.GetFileName(f)).Order().ToArray()
        : [];

    private static readonly Member Paul = new("paul", new Uri("http://paul:8096/"), "tp");
    private static readonly Member Lea = new("lea", new Uri("http://lea:8096/"), "tl");

    private static CatalogEntry Movie(string name, string tmdb, string id) =>
        new(new Title(TitleKind.Movie, name, 2024, new Dictionary<string, string> { ["Tmdb"] = tmdb }), id);

    private static CatalogEntry Episode(string series, string tvdb, int s, int e, string id) =>
        new(new Title(TitleKind.Episode, "ep", null, new Dictionary<string, string>(), series, 2022, new Dictionary<string, string> { ["Tvdb"] = tvdb }, s, e), id);

    private CircleSync Sync() => new(_source, Path.Combine(_dir, "circle"), Path.Combine(_dir, "data"), new PlayLinks("http://localhost:8096/", "sec"));

    private Task<SyncReport> Run(params Member[] members) => Sync().WriteAsync([], members, CancellationToken.None);

    private string[] Strms() => Directory.Exists(Path.Combine(_dir, "circle"))
        ? Directory.GetFiles(Path.Combine(_dir, "circle"), "*.strm", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Path.Combine(_dir, "circle"), f).Replace('\\', '/')).Order().ToArray()
        : [];

    [Fact]
    public async Task Reachable_member_titles_land_in_the_circle_libraries_with_a_local_play_url()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1"), Episode("Silo", "403245", 1, 1, "p2")]);

        var report = await Run(Paul);

        Assert.Equal(MemberStatus.Reachable, report.Members["paul"]);
        Assert.Equal(2, report.RemoteTitles);
        Assert.True(report.Changed);
        Assert.Equal(
            ["movies/Dune (2024) [tmdbid-693134]/Dune (2024) [tmdbid-693134].strm", "shows/Silo (2022) [tvdbid-403245]/Season 01/Silo S01E01.strm"],
            Strms());
        var strm = File.ReadAllText(Path.Combine(_dir, "circle", Strms()[0]));
        Assert.Equal("http://localhost:8096/JellyShare/Play/movie-tmdb-693134?s=sec\n", strm);
    }

    [Fact]
    public async Task Libraries_describe_one_folder_per_kind_under_the_circle_root()
    {
        var libs = Sync().Libraries;

        Assert.Equal([LibraryKind.Movies, LibraryKind.Shows], libs.Select(l => l.Kind));
        Assert.All(libs, l => Assert.StartsWith(Path.Combine(_dir, "circle"), l.Path, StringComparison.Ordinal));
        Assert.Equal(2, libs.Select(l => l.Name).Distinct().Count());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Copy_index_lists_every_copy_per_remote_title()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1")]);
        _source.Answers["lea"] = new CatalogResult.Read([Movie("Dune", "693134", "l1")]);

        await Run(Paul, Lea);

        var index = JsonSerializer.Deserialize<Dictionary<string, List<Copy>>>(File.ReadAllText(Path.Combine(_dir, "data", "index.json")))!;
        Assert.Equal([new Copy("lea", "l1"), new Copy("paul", "p1")], index["movie-tmdb-693134"]);
    }

    [Fact]
    public async Task Offline_member_keeps_titles_from_the_last_good_read()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1")]);
        await Run(Paul);

        _source.Answers["paul"] = new CatalogResult.Offline("connection refused");
        var report = await Run(Paul);

        Assert.Equal(MemberStatus.Offline, report.Members["paul"]);
        Assert.Single(Strms());
        Assert.False(report.Changed);
    }

    [Fact]
    public async Task Offline_member_never_read_contributes_nothing_and_does_not_fail()
    {
        _source.Answers["paul"] = new CatalogResult.Offline("timeout");

        var report = await Run(Paul);

        Assert.Equal(MemberStatus.Offline, report.Members["paul"]);
        Assert.Empty(Strms());
    }

    [Fact]
    public async Task One_offline_member_does_not_stop_the_others()
    {
        _source.Answers["paul"] = new CatalogResult.Offline("unreadable response");
        _source.Answers["lea"] = new CatalogResult.Read([Movie("Dune", "693134", "l1")]);

        var report = await Run(Paul, Lea);

        Assert.Equal(MemberStatus.Reachable, report.Members["lea"]);
        Assert.Single(Strms());
    }

    [Fact]
    public async Task Revoked_member_titles_go_at_once_and_their_cache_is_forgotten()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1")]);
        await Run(Paul);

        _source.Answers["paul"] = new CatalogResult.Revoked("401");
        var revoked = await Run(Paul);
        Assert.Equal(MemberStatus.Revoked, revoked.Members["paul"]);
        Assert.Empty(Strms());

        // Even if Paul is then merely offline, nothing comes back from a stale cache.
        _source.Answers["paul"] = new CatalogResult.Offline("timeout");
        await Run(Paul);
        Assert.Empty(Strms());
    }

    private static CatalogEntry[] Movies(int count) =>
        Enumerable.Range(1, count).Select(i => Movie("M" + i, (1000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), "p" + i)).ToArray();

    private MemberState StateOf(string member) => CircleState.Load(Path.Combine(_dir, "data")).Members[member];

    [Fact]
    public async Task A_catalog_that_lost_more_than_half_its_titles_is_held_for_one_sync()
    {
        // An owner's server can briefly answer with a partial Catalog (rebuilt library, access unticked by mistake):
        // dropping everything at once would empty the viewer's Circle libraries for a whole Sync interval.
        _source.Answers["paul"] = new CatalogResult.Read(Movies(10));
        await Run(Paul);

        _source.Answers["paul"] = new CatalogResult.Read(Movies(2));
        var held = await Run(Paul);
        Assert.Equal(10, Strms().Length);
        Assert.Equal(MemberStatus.Reachable, held.Members["paul"]);
        Assert.Equal(10, StateOf("paul").Titles);
        Assert.Contains("10 to 2", StateOf("paul").Reason, StringComparison.Ordinal);

        // The next Sync sees the same drop: it was real.
        await Run(Paul);
        Assert.Equal(2, Strms().Length);
        Assert.Null(StateOf("paul").Reason);
    }

    [Fact]
    public async Task A_held_drop_that_recovers_is_forgotten()
    {
        _source.Answers["paul"] = new CatalogResult.Read(Movies(10));
        await Run(Paul);
        _source.Answers["paul"] = new CatalogResult.Read([]);
        await Run(Paul);

        _source.Answers["paul"] = new CatalogResult.Read(Movies(10));
        await Run(Paul);
        _source.Answers["paul"] = new CatalogResult.Read([]);
        await Run(Paul);

        Assert.Equal(10, Strms().Length); // a new drop is held again, not applied on the strength of the old one
    }

    [Theory]
    [InlineData(10, 5)] // half: applied at once
    [InlineData(3, 0)] // tiny Catalogs are not guarded
    public async Task Smaller_drops_apply_at_once(int before, int after)
    {
        _source.Answers["paul"] = new CatalogResult.Read(Movies(before));
        await Run(Paul);

        _source.Answers["paul"] = new CatalogResult.Read(Movies(after));
        await Run(Paul);

        Assert.Equal(after, Strms().Length);
    }

    [Fact]
    public async Task Member_who_left_the_circle_disappears_at_the_next_sync()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1")]);
        _source.Answers["lea"] = new CatalogResult.Read([Movie("Sintel", "45745", "l1")]);
        await Run(Paul, Lea);

        var report = await Run(Lea);

        Assert.Equal(["movies/Sintel (2024) [tmdbid-45745]/Sintel (2024) [tmdbid-45745].strm"], Strms());
        Assert.False(report.Members.ContainsKey("paul"));
    }

    [Fact]
    public async Task Own_titles_hide_remote_ones()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1")]);

        var report = await Sync().WriteAsync([Movie("Dune", "693134", "mine").Title], [Paul], CancellationToken.None);

        Assert.Equal(0, report.RemoteTitles);
        Assert.Empty(Strms());
    }

    [Fact]
    public async Task Changed_bitrate_cap_asks_to_reprobe_that_members_titles_only()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1")], BitrateCap: null);
        _source.Answers["lea"] = new CatalogResult.Read([Movie("Sintel", "45745", "l1")], BitrateCap: 20_000_000);
        Assert.Empty((await Run(Paul, Lea)).Reprobe); // first read: nothing was probed under another cap

        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1")], BitrateCap: 8_000_000);
        var report = await Run(Paul, Lea);

        var path = Assert.Single(report.Reprobe);
        Assert.EndsWith("Dune (2024) [tmdbid-693134].strm", path, StringComparison.Ordinal);
        Assert.True(Path.IsPathRooted(path) && File.Exists(path));
    }

    [Fact]
    public async Task A_file_the_owner_replaced_with_other_tracks_is_probed_again()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1") with { Media = "h264|aac:eng" }, Movie("Sintel", "45745", "p2") with { Media = "h264|aac:eng" }]);
        await Run(Paul);

        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1") with { Media = "hevc|aac:eng|aac:fra" }, Movie("Sintel", "45745", "p2") with { Media = "h264|aac:eng" }]);
        var report = await Run(Paul);

        Assert.EndsWith("Dune (2024) [tmdbid-693134].strm", Assert.Single(report.Reprobe), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_title_now_played_from_another_file_is_probed_again()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1")]);
        await Run(Paul);

        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p9")]); // a new file, so a new item on the owner's server
        var report = await Run(Paul);

        Assert.EndsWith("Dune (2024) [tmdbid-693134].strm", Assert.Single(report.Reprobe), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unchanged_cap_or_offline_member_asks_for_no_reprobe()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1")], BitrateCap: 8_000_000);
        await Run(Paul);
        Assert.Empty((await Run(Paul)).Reprobe);

        _source.Answers["paul"] = new CatalogResult.Offline("timeout");
        Assert.Empty((await Run(Paul)).Reprobe);
    }

    [Fact]
    public async Task External_subtitles_of_the_first_copy_land_next_to_the_strm()
    {
        _source.Answers["lea"] = new CatalogResult.Read([WithSubs(Movie("Dune", "693134", "l1"), EnSrt, FrForced)]);
        _source.Answers["paul"] = new CatalogResult.Read([WithSubs(Movie("Dune", "693134", "p1"), new ExternalSubtitle(0, "subrip", "deu", false, false))]);
        _source.SubtitleTexts[("l1", 0)] = "hello";
        _source.SubtitleTexts[("l1", 1)] = "bonjour";

        var report = await Run(Paul, Lea);

        Assert.Equal(["Dune (2024) [tmdbid-693134].eng.srt", "Dune (2024) [tmdbid-693134].fra.forced.srt"], Files(".srt"));
        var fr = Directory.GetFiles(Path.Combine(_dir, "circle"), "*.fra.forced.srt", SearchOption.AllDirectories).Single();
        Assert.Equal("bonjour", File.ReadAllText(fr));
        Assert.DoesNotContain(_source.SubtitleCalls, c => c.Member == "paul"); // only the first Copy's subtitles
        Assert.True(report.Changed);
    }

    [Fact]
    public async Task Subtitles_are_downloaded_once_and_removed_with_their_title()
    {
        _source.Answers["lea"] = new CatalogResult.Read([WithSubs(Movie("Dune", "693134", "l1"), EnSrt)]);
        _source.SubtitleTexts[("l1", 0)] = "hello";
        var first = await Run(Lea);
        var second = await Run(Lea);

        Assert.Single(_source.SubtitleCalls);
        Assert.EndsWith("Dune (2024) [tmdbid-693134].strm", Assert.Single(first.Reprobe), StringComparison.Ordinal); // new subtitle: Home server must look again
        Assert.False(second.Changed);
        Assert.Empty(second.Reprobe);

        _source.Answers["lea"] = new CatalogResult.Read([]);
        await Run(Lea);
        Assert.Empty(Files(".srt"));
    }

    [Fact]
    public async Task Failed_subtitle_download_is_skipped_and_retried_next_sync()
    {
        _source.Answers["lea"] = new CatalogResult.Read([WithSubs(Movie("Dune", "693134", "l1"), EnSrt)]);

        await Run(Lea); // download fails (null)
        Assert.Empty(Files(".srt"));
        Assert.Single(Files(".strm"));

        _source.SubtitleTexts[("l1", 0)] = "hello";
        await Run(Lea);
        Assert.Single(Files(".srt"));
    }

    [Fact]
    public async Task Image_subtitles_are_not_fetched_and_same_language_twice_keeps_both()
    {
        _source.Answers["lea"] = new CatalogResult.Read([WithSubs(
            Movie("Dune", "693134", "l1"),
            new ExternalSubtitle(0, "PGSSUB", "eng", false, false),
            new ExternalSubtitle(1, "ass", "fra", false, false),
            new ExternalSubtitle(2, "subrip", "fra", false, true))]);
        _source.SubtitleTexts[("l1", 1)] = "a";
        _source.SubtitleTexts[("l1", 2)] = "b";

        await Run(Lea);

        Assert.DoesNotContain(_source.SubtitleCalls, c => c.Index == 0);
        Assert.Equal(["Dune (2024) [tmdbid-693134].fra.ass", "Dune (2024) [tmdbid-693134].fra.sdh.srt"], Files(".ass").Concat(Files(".srt")).Order().ToArray());
    }

    [Fact]
    public async Task Second_identical_sync_changes_nothing()
    {
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1")]);
        await Run(Paul);

        Assert.False((await Run(Paul)).Changed);
    }

    [Fact]
    public async Task Titles_without_an_id_are_counted_and_named_on_the_member_state()
    {
        var noIds = new Dictionary<string, string>();
        var homeVideo = new CatalogEntry(new Title(TitleKind.Movie, "Holiday", 2019, noIds), "p2");
        var unknownShow = new CatalogEntry(new Title(TitleKind.Episode, "ep", null, noIds, "Home videos", null, noIds, 1, 3), "p3");
        _source.Answers["paul"] = new CatalogResult.Read([Movie("Dune", "693134", "p1"), homeVideo, unknownShow]);

        await Run(Paul);

        var state = StateOf("paul");
        Assert.Equal(3, state.Titles);
        Assert.Equal(2, state.Unidentified);
        Assert.Equal(["Holiday (2019)", "Home videos S01E03"], state.UnidentifiedNames);
    }

    [Fact]
    public async Task At_most_twenty_unidentified_titles_are_named()
    {
        var noIds = new Dictionary<string, string>();
        _source.Answers["paul"] = new CatalogResult.Read(Enumerable.Range(1, 25)
            .Select(i => new CatalogEntry(new Title(TitleKind.Movie, $"Clip {i:00}", null, noIds), $"p{i}")).ToList());

        await Run(Paul);

        var state = StateOf("paul");
        Assert.Equal(25, state.Unidentified);
        Assert.Equal(20, state.UnidentifiedNames!.Count);
        Assert.Equal("Clip 01", state.UnidentifiedNames[0]);
    }

    [Fact]
    public async Task Each_version_gets_its_own_strm_playing_that_member_and_file_next_to_the_automatic_one()
    {
        var dune = new Title(TitleKind.Movie, "Dune", 2024, new Dictionary<string, string> { ["Tmdb"] = "693134" });
        _source.Answers["paul"] = new CatalogResult.Read([new CatalogEntry(dune, "p1", Sources: [new SourceFile("p1", 1920)])]);
        _source.Answers["lea"] = new CatalogResult.Read([new CatalogEntry(dune, "l1", Sources: [new SourceFile("l1", 3840)])]);

        await Run(Paul, Lea);
        await Run(Paul, Lea);

        Assert.Equal(
            ["movies/Dune (2024) [tmdbid-693134]/Dune (2024) [tmdbid-693134] - lea 4K.strm",
             "movies/Dune (2024) [tmdbid-693134]/Dune (2024) [tmdbid-693134] - paul Full HD.strm",
             "movies/Dune (2024) [tmdbid-693134]/Dune (2024) [tmdbid-693134].strm"],
            Strms());
        Assert.Equal("http://localhost:8096/JellyShare/Play/movie-tmdb-693134?s=sec\n", File.ReadAllText(Path.Combine(_dir, "circle", Strms()[2])));
        Assert.Equal("http://localhost:8096/JellyShare/Play/movie-tmdb-693134?c=paul&i=p1&v=p1&s=sec\n", File.ReadAllText(Path.Combine(_dir, "circle", Strms()[1])));
    }

    [Fact]
    public async Task Versions_of_a_title_new_on_disk_wait_for_a_second_pass_after_the_scan()
    {
        // In one scan Jellyfin gives a renamed title's watch state to whichever new item it meets first, often a version
        // (measured on 12.4): the title's own .strm must be scanned alone first.
        var dune = new Title(TitleKind.Movie, "Dune", 2024, new Dictionary<string, string> { ["Tmdb"] = "693134" });
        _source.Answers["paul"] = new CatalogResult.Read([new CatalogEntry(dune, "p1", Sources: [new SourceFile("p1", 1920), new SourceFile("p2", 3840)])]);

        var first = await Run(Paul);

        Assert.Equal(["movies/Dune (2024) [tmdbid-693134]/Dune (2024) [tmdbid-693134].strm"], Strms());
        Assert.Equal(2, first.VersionsWithheld);

        var second = await Run(Paul);

        Assert.Equal(3, Strms().Length);
        Assert.Equal(0, second.VersionsWithheld);
        Assert.True(second.Changed);
    }

    [Fact]
    public async Task An_unidentified_title_named_after_its_folder_shows_its_year_once()
    {
        // Before fetching metadata, Jellyfin names an item after its folder, year and tags included.
        var noIds = new Dictionary<string, string>();
        _source.Answers["paul"] = new CatalogResult.Read([new CatalogEntry(new Title(TitleKind.Movie, "Big Test Movie (2024) [imdbid-]", 2024, noIds), "p1")]);

        await Run(Paul);

        Assert.Equal(["Big Test Movie (2024)"], StateOf("paul").UnidentifiedNames);
    }
}
