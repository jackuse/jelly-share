using System.Diagnostics;
using JellyShare.Core;
using Xunit;
using Xunit.Abstractions;

namespace JellyShare.Core.Tests;

/// <summary>A big Circle: two Members with large, overlapping Catalogs. Bounds are generous; the timings are printed.</summary>
public sealed class CircleSyncScaleTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jellyshare-scale-" + Guid.NewGuid().ToString("N"));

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

    private static IEnumerable<CatalogEntry> Movies(string member, int from, int count) =>
        Enumerable.Range(from, count).Select(i =>
            new CatalogEntry(new Title(TitleKind.Movie, "Movie " + i, 1950 + (i % 70), new Dictionary<string, string> { ["Tmdb"] = (100000 + i).ToString() }), member + "-m" + i));

    private static IEnumerable<CatalogEntry> Episodes(string member, int shows) =>
        Enumerable.Range(0, shows).SelectMany(s => Enumerable.Range(1, 20).Select(e =>
            new CatalogEntry(
                new Title(TitleKind.Episode, "ep", null, new Dictionary<string, string>(), "Show " + s, 2000 + (s % 25), new Dictionary<string, string> { ["Tvdb"] = (300000 + s).ToString() }, 1 + (e / 11), e),
                member + "-s" + s + "e" + e)));

    [Fact]
    public async Task Ten_thousand_titles_sync_in_seconds_and_a_sync_after_the_versions_pass_is_a_no_op()
    {
        // Paul: movies 0-5999 + 150 shows; Lea: movies 3000-8999 + 100 shows (half overlap) => 9000 movies, 3000 episodes.
        var answers = new Dictionary<string, CatalogResult>
        {
            ["paul"] = new CatalogResult.Read(Movies("paul", 0, 6000).Concat(Episodes("paul", 150)).ToList()),
            ["lea"] = new CatalogResult.Read(Movies("lea", 3000, 6000).Concat(Episodes("lea", 100)).ToList()),
        };
        Member[] members = [new("paul", new Uri("http://paul:8096/"), "t1"), new("lea", new Uri("http://lea:8096/"), "t2")];
        var sync = new CircleSync(new Source(answers), Path.Combine(_dir, "circle"), Path.Combine(_dir, "data"), new PlayLinks("http://localhost:8096", "sec"));

        var watch = Stopwatch.StartNew();
        var first = await sync.WriteAsync([], members, CancellationToken.None);
        var firstTime = watch.Elapsed;
        watch.Restart();
        var versions = await sync.WriteAsync([], members, CancellationToken.None); // the titles both have get their versions
        var versionsTime = watch.Elapsed;
        watch.Restart();
        var second = await sync.WriteAsync([], members, CancellationToken.None);
        var secondTime = watch.Elapsed;
        output.WriteLine($"first Sync: {first.RemoteTitles} Remote titles in {firstTime.TotalSeconds:F2} s; versions pass: {versionsTime.TotalSeconds:F2} s; then: {secondTime.TotalSeconds:F2} s");

        Assert.Equal(9000 + 3000, first.RemoteTitles);
        Assert.Equal(2 * (3000 + 100 * 20), first.VersionsWithheld); // overlap: 3000 movies and 100 shows, two Copies each
        Assert.True(versions.Changed);
        Assert.False(second.Changed);
        Assert.True(firstTime < TimeSpan.FromSeconds(60), $"first Sync took {firstTime}");
        Assert.True(secondTime < TimeSpan.FromSeconds(30), $"second Sync took {secondTime}");
    }
}
