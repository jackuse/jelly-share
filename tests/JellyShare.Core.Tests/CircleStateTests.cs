using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>What the last Sync saw of each Member, kept for the config page.</summary>
public sealed class CircleStateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jellyshare-state-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, CatalogResult> _answers = new();
    private DateTimeOffset _now = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed class Source(Dictionary<string, CatalogResult> answers) : ICatalogSource
    {
        public Task<CatalogResult> ReadAsync(Member member, CancellationToken ct) => Task.FromResult(answers[member.Name]);

        public Task<string?> ReadSubtitleAsync(Member member, string itemId, ExternalSubtitle subtitle, CancellationToken ct) =>
            Task.FromResult<string?>(null);
    }

    private static readonly Member Paul = new("paul", new Uri("http://paul:8096/"), "tp");
    private static readonly Member Lea = new("lea", new Uri("http://lea:8096/"), "tl");

    private static CatalogEntry Movie(string tmdb, string id) =>
        new(new Title(TitleKind.Movie, "m" + tmdb, 2024, new Dictionary<string, string> { ["Tmdb"] = tmdb }), id);

    private string Data => Path.Combine(_dir, "data");

    private Task Run(params Member[] members) =>
        new CircleSync(new Source(_answers), Path.Combine(_dir, "circle"), Data, new PlayLinks("http://localhost:8096", "sec"), () => _now)
            .WriteAsync([], members, CancellationToken.None);

    [Fact]
    public void No_sync_yet_gives_an_empty_state()
    {
        var state = CircleState.Load(Data);

        Assert.Null(state.LastSync);
        Assert.Empty(state.Members);
    }

    [Fact]
    public async Task Reachable_member_is_recorded_with_its_titles_and_cap()
    {
        _answers["paul"] = new CatalogResult.Read([Movie("1", "p1"), Movie("2", "p2")], BitrateCap: 4_000_000);

        await Run(Paul);

        var state = CircleState.Load(Data);
        Assert.Equal(_now, state.LastSync);
        Assert.Equal(2, state.RemoteTitles);
        var paul = state.Members["paul"];
        Assert.Equal(MemberStatus.Reachable, paul.Status);
        Assert.Null(paul.Reason);
        Assert.Equal(2, paul.Titles);
        Assert.Equal(4_000_000, paul.BitrateCap);
        Assert.Equal(_now, paul.LastReachable);
    }

    [Fact]
    public async Task Offline_member_keeps_its_cached_titles_and_when_it_was_last_reachable()
    {
        _answers["paul"] = new CatalogResult.Read([Movie("1", "p1")]);
        await Run(Paul);
        var seen = _now;

        _now = _now.AddHours(6);
        _answers["paul"] = new CatalogResult.Offline("connection refused");
        await Run(Paul);

        var paul = CircleState.Load(Data).Members["paul"];
        Assert.Equal(MemberStatus.Offline, paul.Status);
        Assert.Equal("connection refused", paul.Reason);
        Assert.Equal(1, paul.Titles);
        Assert.Equal(seen, paul.LastReachable);
        Assert.Equal(_now, CircleState.Load(Data).LastSync);
    }

    [Fact]
    public async Task Revoked_member_shares_nothing()
    {
        _answers["paul"] = new CatalogResult.Read([Movie("1", "p1")]);
        await Run(Paul);

        _answers["paul"] = new CatalogResult.Revoked("401");
        await Run(Paul);

        var paul = CircleState.Load(Data).Members["paul"];
        Assert.Equal(MemberStatus.Revoked, paul.Status);
        Assert.Equal(0, paul.Titles);
    }

    [Fact]
    public async Task Member_who_left_is_forgotten()
    {
        _answers["paul"] = new CatalogResult.Read([Movie("1", "p1")]);
        _answers["lea"] = new CatalogResult.Read([Movie("2", "l1")]);
        await Run(Paul, Lea);

        await Run(Lea);

        Assert.Equal(["lea"], CircleState.Load(Data).Members.Keys);
    }
}
