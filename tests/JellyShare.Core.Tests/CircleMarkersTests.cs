using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>Intro and credits markers of Remote titles, read from the owner of the Copy that plays.</summary>
public sealed class CircleMarkersTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jellyshare-markers-" + Guid.NewGuid().ToString("N"));
    private readonly FakeOwners _owners = new();
    private DateTimeOffset _now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed class FakeOwners : IMarkerSource
    {
        public Dictionary<(string Member, string ItemId), MarkersResult> Answers { get; } = new();

        public List<(string Member, string ItemId)> Calls { get; } = [];

        public Task<MarkersResult> ReadMarkersAsync(Member member, string itemId, CancellationToken ct)
        {
            Calls.Add((member.Name, itemId));
            return Task.FromResult(Answers.GetValueOrDefault((member.Name, itemId), new MarkersResult.Unavailable("offline")));
        }
    }

    private static readonly Member Paul = new("paul", new Uri("http://paul:8096/"), "tp");
    private static readonly Member Lea = new("lea", new Uri("http://lea:8096/"), "tl");
    private static readonly Marker Intro = new("Intro", 10_000_000, 600_000_000);

    private static Dictionary<string, IReadOnlyList<Copy>> Index(params Copy[] copies) => new() { ["episode-tvdb-1-s01e01"] = copies };

    private CircleMarkers Markers() => new(_owners, _dir, () => _now);

    private Task<IReadOnlyList<Marker>?> Fetch(CircleMarkers markers, IReadOnlyDictionary<string, IReadOnlyList<Copy>> index, params Member[] members) =>
        markers.FetchAsync("episode-tvdb-1-s01e01", index, members, CancellationToken.None);

    [Fact]
    public async Task Markers_come_from_the_owner_of_the_first_copy_the_one_that_plays()
    {
        _owners.Answers[("lea", "l1")] = new MarkersResult.Read([Intro]);
        _owners.Answers[("paul", "p1")] = new MarkersResult.Read([new Marker("Outro", 1, 2)]);

        var found = await Fetch(Markers(), Index(new Copy("lea", "l1"), new Copy("paul", "p1")), Paul, Lea);

        Assert.Equal([Intro], found);
        Assert.Equal([("lea", "l1")], _owners.Calls);
    }

    [Fact]
    public async Task Found_markers_are_not_asked_again_for_a_month()
    {
        _owners.Answers[("paul", "p1")] = new MarkersResult.Read([Intro]);
        var index = Index(new Copy("paul", "p1"));
        await Fetch(Markers(), index, Paul);

        _now = _now.AddDays(29);
        Assert.Null(await Fetch(Markers(), index, Paul)); // null: keep what the server already has
        _now = _now.AddDays(2);
        Assert.Equal([Intro], await Fetch(Markers(), index, Paul));
        Assert.Equal(2, _owners.Calls.Count);
    }

    [Fact]
    public async Task A_title_without_markers_is_asked_again_a_day_later_the_owner_may_analyse_it_since()
    {
        _owners.Answers[("paul", "p1")] = new MarkersResult.Read([]);
        var index = Index(new Copy("paul", "p1"));
        Assert.Equal([], await Fetch(Markers(), index, Paul));

        _now = _now.AddHours(12);
        Assert.Null(await Fetch(Markers(), index, Paul));
        _owners.Answers[("paul", "p1")] = new MarkersResult.Read([Intro]);
        _now = _now.AddHours(13);
        Assert.Equal([Intro], await Fetch(Markers(), index, Paul));
    }

    [Fact]
    public async Task A_title_now_played_from_another_copy_is_asked_at_once()
    {
        _owners.Answers[("paul", "p1")] = new MarkersResult.Read([Intro]);
        _owners.Answers[("lea", "l1")] = new MarkersResult.Read([]);
        await Fetch(Markers(), Index(new Copy("paul", "p1")), Paul, Lea);

        Assert.Equal([], await Fetch(Markers(), Index(new Copy("lea", "l1"), new Copy("paul", "p1")), Paul, Lea));
    }

    [Fact]
    public async Task An_unreachable_owner_keeps_the_markers_already_there_and_is_asked_again_next_time()
    {
        var index = Index(new Copy("paul", "p1"));
        Assert.Null(await Fetch(Markers(), index, Paul)); // offline

        _owners.Answers[("paul", "p1")] = new MarkersResult.Read([Intro]);
        Assert.Equal([Intro], await Fetch(Markers(), index, Paul));
    }

    [Fact]
    public async Task Unknown_titles_and_members_who_left_give_nothing_to_change()
    {
        Assert.Null(await Markers().FetchAsync("movie-tmdb-404", Index(new Copy("paul", "p1")), [Paul], CancellationToken.None));
        Assert.Null(await Fetch(Markers(), Index(new Copy("gone", "g1")), Paul));
        Assert.Empty(_owners.Calls);
    }

    [Fact]
    public async Task The_log_survives_a_restart_and_keeps_only_the_last_answer_per_title()
    {
        _owners.Answers[("paul", "p1")] = new MarkersResult.Read([]);
        var index = Index(new Copy("paul", "p1"));
        for (var day = 0; day < 10; day++)
        {
            _now = _now.AddDays(1);
            await Fetch(Markers(), index, Paul);
        }

        _now = _now.AddHours(1);
        Assert.Null(await Fetch(Markers(), index, Paul)); // a new instance, as after a restart: asked an hour ago
        Assert.True(File.ReadAllLines(Path.Combine(_dir, "markers.log")).Length <= 4, "the log is compacted");
    }
}
