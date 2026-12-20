using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>Which never-probed Remote titles are worth a probe: probing one with no reachable Copy only fails.</summary>
public sealed class ProbePlanTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<Copy>> Index = new Dictionary<string, IReadOnlyList<Copy>>
    {
        ["movie-tmdb-1"] = [new Copy("paul", "p1")],
        ["movie-tmdb-2"] = [new Copy("paul", "p2"), new Copy("lea", "l2")],
    };

    private static CircleState State(MemberStatus paul, MemberStatus lea) => new(DateTimeOffset.UnixEpoch, 2, new Dictionary<string, MemberState>
    {
        ["paul"] = new(paul, null, 2, null, null),
        ["lea"] = new(lea, null, 1, null, null),
    });

    private static string Url(string key) => new PlayLinks("http://localhost:8096", "sec").Title(key) + "\n";

    [Fact]
    public void A_title_whose_owner_is_reachable_is_probed() =>
        Assert.True(ProbePlan.HasReachableCopy(Url("movie-tmdb-1"), Index, State(MemberStatus.Reachable, MemberStatus.Offline)));

    [Fact]
    public void A_title_whose_only_owner_is_offline_waits() =>
        Assert.False(ProbePlan.HasReachableCopy(Url("movie-tmdb-1"), Index, State(MemberStatus.Offline, MemberStatus.Reachable)));

    [Fact]
    public void One_reachable_copy_is_enough() =>
        Assert.True(ProbePlan.HasReachableCopy(Url("movie-tmdb-2"), Index, State(MemberStatus.Revoked, MemberStatus.Reachable)));

    [Fact]
    public void A_title_the_index_does_not_know_is_not_probed() =>
        Assert.False(ProbePlan.HasReachableCopy(Url("movie-tmdb-9"), Index, State(MemberStatus.Reachable, MemberStatus.Reachable)));

    [Fact]
    public void Without_any_recorded_state_the_title_is_probed() =>
        Assert.True(ProbePlan.HasReachableCopy(Url("movie-tmdb-1"), Index, CircleState.Empty));

    [Theory]
    [InlineData("http://localhost:8096/JellyShare/Play/movie-tmdb-1?s=x", "movie-tmdb-1")]
    [InlineData("http://localhost:8099/jf/JellyShare/Play/show-tvdb-4-s01e02\n", "show-tvdb-4-s01e02")]
    [InlineData("http://localhost:8096/JellyShare/Play/movie-tmdb-1", "movie-tmdb-1")]
    [InlineData("not a play url", null)]
    public void Key_is_read_from_the_strm_url(string url, string? key) =>
        Assert.Equal(key, ProbePlan.KeyOf(url));

    private static string VersionUrl(string key, string member, string item) =>
        new PlayLinks("http://localhost:8096", "sec").Version(key, new TitleVersion(new Copy(member, item), "src 1", "x", "x.strm")) + "\n";

    [Fact]
    public void A_version_waits_while_its_own_owner_is_offline_even_if_another_copy_is_reachable() =>
        Assert.False(ProbePlan.HasReachableCopy(VersionUrl("movie-tmdb-2", "lea", "l2"), Index, State(MemberStatus.Reachable, MemberStatus.Offline)));

    [Fact]
    public void A_version_is_probed_when_its_owner_is_reachable() =>
        Assert.True(ProbePlan.HasReachableCopy(VersionUrl("movie-tmdb-2", "lea", "l2"), Index, State(MemberStatus.Offline, MemberStatus.Reachable)));

    [Fact]
    public void The_chosen_version_is_read_back_from_its_play_url()
    {
        Assert.Equal(new VersionChoice("lea", "l2", "src 1"), ProbePlan.ChoiceOf(VersionUrl("movie-tmdb-2", "lea", "l2")));
        Assert.Null(ProbePlan.ChoiceOf(Url("movie-tmdb-2")));
    }
}
