using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

public class CirclePlannerTests
{
    private static Dictionary<string, string> Ids(params (string K, string V)[] ids) => ids.ToDictionary(i => i.K, i => i.V);

    private static Title Movie(string name, int? year, params (string, string)[] ids) => new(TitleKind.Movie, name, year, Ids(ids));

    private static Title Ep(string series, int? seriesYear, int s, int e, params (string, string)[] seriesIds) =>
        new(TitleKind.Episode, $"Episode {e}", null, Ids(), series, seriesYear, Ids(seriesIds), s, e);

    private static MemberCatalog Catalog(string member, params (Title T, string Id)[] entries) =>
        new(member, entries.Select(x => new CatalogEntry(x.T, x.Id)).ToList());

    [Fact]
    public void Movie_from_a_member_becomes_a_remote_title_named_for_jellyfin()
    {
        var plan = CirclePlanner.Plan([], [Catalog("paul", (Movie("Dune: Part Two", 2024, ("Tmdb", "693134")), "p1"))]);

        var title = Assert.Single(plan);
        Assert.Equal("movie-tmdb-693134", title.Key);
        Assert.Equal("movies/Dune Part Two (2024) [tmdbid-693134]/Dune Part Two (2024) [tmdbid-693134].strm", title.RelativePath);
        Assert.Equal([new Copy("paul", "p1")], title.Copies);
    }

    [Fact]
    public void Same_movie_at_two_members_is_one_remote_title_with_two_copies()
    {
        var plan = CirclePlanner.Plan([], [
            Catalog("lea", (Movie("Dune 2", 2024, ("Tmdb", "693134")), "l1")),
            Catalog("paul", (Movie("Dune: Part Two", 2024, ("Tmdb", "693134"), ("Imdb", "tt15239678")), "p1")),
        ]);

        var title = Assert.Single(plan);
        Assert.Equal([new Copy("lea", "l1"), new Copy("paul", "p1")], title.Copies);
        Assert.StartsWith("movies/Dune 2 (2024)", title.RelativePath); // first Member by name gives the name
    }

    [Theory]
    [InlineData("alice", "bob")] // the IMDB-only Copy is read first
    [InlineData("bob", "alice")] // the TMDB+IMDB Copy is read first
    public void Same_movie_known_by_different_ids_at_two_members_is_one_remote_title(string imdbOnly, string both)
    {
        var plan = CirclePlanner.Plan([], [
            Catalog(imdbOnly, (Movie("Dune: Part Two", 2024, ("Imdb", "tt15239678")), "x1")),
            Catalog(both, (Movie("Dune: Part Two", 2024, ("Tmdb", "693134"), ("Imdb", "tt15239678")), "y1")),
        ]);

        var title = Assert.Single(plan);
        Assert.Equal(2, title.Copies.Count);
    }

    [Fact]
    public void Ids_bridge_transitively_across_three_members()
    {
        // a: TMDB only, b: TMDB + IMDB, c: IMDB only. a and c share no id, yet all three are the same movie.
        var plan = CirclePlanner.Plan([], [
            Catalog("a", (Movie("Dune", 2024, ("Tmdb", "693134")), "a1")),
            Catalog("c", (Movie("Dune", 2024, ("Imdb", "tt15239678")), "c1")),
            Catalog("b", (Movie("Dune", 2024, ("Tmdb", "693134"), ("Imdb", "tt15239678")), "b1")),
        ]);

        Assert.Equal(3, Assert.Single(plan).Copies.Count);
    }

    [Fact]
    public void Own_copy_hides_the_remote_title_even_when_matched_by_another_id()
    {
        var own = new[] { Movie("Dune Part Two", 2024, ("Imdb", "tt15239678")) };
        var plan = CirclePlanner.Plan(own, [Catalog("paul", (Movie("Dune: Part Two", 2024, ("Tmdb", "693134"), ("Imdb", "tt15239678")), "p1"))]);

        Assert.Empty(plan);
    }

    [Fact]
    public void Titles_without_tmdb_imdb_or_tvdb_ids_are_skipped()
    {
        var plan = CirclePlanner.Plan([], [Catalog("paul", (Movie("Holiday 2019", 2019), "p1"), (Ep("Home videos", null, 1, 1), "p2"))]);

        Assert.Empty(plan);
    }

    [Fact]
    public void Series_split_across_members_merge_per_episode_into_one_folder()
    {
        var plan = CirclePlanner.Plan([], [
            Catalog("paul", (Ep("The Bear", 2022, 1, 1, ("Tvdb", "403245")), "p1")),
            Catalog("lea", (Ep("Bear, The", 2022, 2, 1, ("Tvdb", "403245")), "l1"), (Ep("Bear, The", 2022, 1, 1, ("Tvdb", "403245")), "l2")),
        ]);

        Assert.Equal(2, plan.Count);
        Assert.All(plan, t => Assert.StartsWith("shows/Bear, The (2022) [tvdbid-403245]/", t.RelativePath));
        var s1e1 = plan.Single(t => t.Key == "episode-tvdb-403245-s01e01");
        Assert.Equal("shows/Bear, The (2022) [tvdbid-403245]/Season 01/Bear, The S01E01.strm", s1e1.RelativePath);
        Assert.Equal([new Copy("lea", "l2"), new Copy("paul", "p1")], s1e1.Copies);
    }

    [Fact]
    public void Series_known_by_different_ids_at_two_members_share_one_folder()
    {
        var plan = CirclePlanner.Plan([], [
            Catalog("paul", (Ep("Silo", 2023, 1, 1, ("Tvdb", "403245"), ("Tmdb", "125988")), "p1")),
            Catalog("lea", (Ep("Silo", 2023, 1, 2, ("Tmdb", "125988")), "l1")),
        ]);

        Assert.Equal(2, plan.Count);
        Assert.Single(plan.Select(t => t.RelativePath[..t.RelativePath.IndexOf("/Season", StringComparison.Ordinal)]).Distinct());
    }

    [Fact]
    public void Same_episode_known_through_different_series_ids_is_one_remote_title()
    {
        var plan = CirclePlanner.Plan([], [
            Catalog("paul", (Ep("Silo", 2023, 1, 1, ("Tvdb", "403245"), ("Tmdb", "125988")), "p1")),
            Catalog("lea", (Ep("Silo", 2023, 1, 1, ("Tmdb", "125988")), "l1")),
        ]);

        Assert.Equal(2, Assert.Single(plan).Copies.Count);
    }

    [Fact]
    public void Own_season_hides_only_those_episodes()
    {
        var own = new[] { Ep("The Bear", 2022, 1, 1, ("Tvdb", "403245")) };
        var plan = CirclePlanner.Plan(own, [Catalog("paul", (Ep("The Bear", 2022, 1, 1, ("Tvdb", "403245")), "p1"), (Ep("The Bear", 2022, 2, 1, ("Tvdb", "403245")), "p2"))]);

        Assert.Equal(["episode-tvdb-403245-s02e01"], plan.Select(t => t.Key));
    }

    [Theory]
    [InlineData("AC/DC: Live?", "AC DC Live")]
    [InlineData("...", "Untitled")]
    [InlineData("Mission: Impossible", "Mission Impossible")]
    public void Names_are_safe_path_segments(string raw, string expected) => Assert.Equal(expected, CirclePlanner.Safe(raw));

    // An owner's server that has not fetched metadata yet still names items after their folder, tags included.
    [Fact]
    public void Raw_folder_names_of_unrefreshed_items_do_not_repeat_the_year_and_id()
    {
        var plan = CirclePlanner.Plan([], [Catalog("paul", (Movie("Cosmos Laundromat (2015) [tmdbid-358332]", 2015, ("Tmdb", "358332")), "p1"))]);

        Assert.Equal("movies/Cosmos Laundromat (2015) [tmdbid-358332]/Cosmos Laundromat (2015) [tmdbid-358332].strm", Assert.Single(plan).RelativePath);
    }

    [Fact]
    public void Raw_series_folder_names_do_not_repeat_the_year_and_id()
    {
        var plan = CirclePlanner.Plan([], [Catalog("paul", (Ep("Silo (2023) [tvdbid-403245]", 2023, 1, 2, ("Tvdb", "403245")), "p1"))]);

        Assert.Equal("shows/Silo (2023) [tvdbid-403245]/Season 01/Silo S01E02.strm", Assert.Single(plan).RelativePath);
    }

    [Fact]
    public void A_file_holding_two_episodes_is_named_with_both_so_the_viewer_sees_both()
    {
        var twoInOne = Ep("Severance", 2022, 1, 1, ("Tvdb", "371980")) with { EpisodeEnd = 2 };

        var plan = CirclePlanner.Plan([], [Catalog("paul", (twoInOne, "p1"))]);

        Assert.Equal("shows/Severance (2022) [tvdbid-371980]/Season 01/Severance S01E01-E02.strm", Assert.Single(plan).RelativePath);
    }

    [Fact]
    public void A_year_that_is_part_of_the_title_is_kept()
    {
        var plan = CirclePlanner.Plan([], [Catalog("paul", (Movie("Blade Runner 2049", 2017, ("Tmdb", "335984")), "p1"))]);

        Assert.Equal("movies/Blade Runner 2049 (2017) [tmdbid-335984]/Blade Runner 2049 (2017) [tmdbid-335984].strm", Assert.Single(plan).RelativePath);
    }

    private static CatalogEntry WithSources(Title t, string id, params (string Id, int? Width)[] sources) =>
        new(t, id, Sources: sources.Select(x => new SourceFile(x.Id, x.Width)).ToList());

    [Fact]
    public void A_title_with_a_single_playable_file_has_no_versions()
    {
        var plan = CirclePlanner.Plan([], [new MemberCatalog("paul", [WithSources(Movie("Dune", 2021, ("Tmdb", "438631")), "p1", ("p1", 1920))])]);

        Assert.Empty(Assert.Single(plan).Versions);
    }

    [Fact]
    public void Copies_at_two_members_become_versions_labelled_with_member_and_quality()
    {
        var dune = Movie("Dune", 2021, ("Tmdb", "438631"));
        var plan = CirclePlanner.Plan([], [
            new MemberCatalog("paul", [WithSources(dune, "p1", ("p1", 1920))]),
            new MemberCatalog("lea", [WithSources(dune, "l1", ("l1", 3840))]),
        ]);

        var title = Assert.Single(plan);
        Assert.Equal(
            [new TitleVersion(new Copy("lea", "l1"), "l1", "lea 4K", "movies/Dune (2021) [tmdbid-438631]/Dune (2021) [tmdbid-438631] - lea 4K.strm"),
             new TitleVersion(new Copy("paul", "p1"), "p1", "paul Full HD", "movies/Dune (2021) [tmdbid-438631]/Dune (2021) [tmdbid-438631] - paul Full HD.strm")],
            title.Versions);
    }

    [Fact]
    public void Several_files_at_one_member_are_versions_and_labels_stay_unique()
    {
        var plan = CirclePlanner.Plan([], [new MemberCatalog("paul", [WithSources(
            Ep("Silo", 2023, 1, 2, ("Tvdb", "403245")), "p1", ("a", 1280), ("b", 1280), ("c", 640), ("d", null))])]);

        Assert.Equal(["paul HD", "paul HD 2", "paul SD", "paul"], Assert.Single(plan).Versions.Select(v => v.Label));
        Assert.Equal("shows/Silo (2023) [tvdbid-403245]/Season 01/Silo S01E02 - paul HD 2.strm", plan[0].Versions[1].RelativePath);
    }

    [Theory]
    [InlineData(3840, "4K")]
    [InlineData(1920, "Full HD")]
    [InlineData(1280, "HD")]
    [InlineData(720, "SD")]
    public void Labels_never_carry_a_resolution_like_1080p_which_makes_jellyfin_promote_that_version(int width, string quality)
    {
        // Jellyfin 12.4 makes an episode version whose name holds "1080p" the main one: a new item, watch state lost.
        Assert.Equal(quality, CirclePlanner.Quality(width));
        Assert.DoesNotMatch(@"\d{3,4}p", CirclePlanner.Quality(width));
    }
}
