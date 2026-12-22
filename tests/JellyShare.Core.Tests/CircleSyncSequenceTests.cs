using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>
/// A whole Sync on a Home server: in which order the Circle libraries are cleaned, created and scanned, through the
/// IHomeServer interface with a Home server kept in memory that records what it was asked.
/// </summary>
public sealed class CircleSyncSequenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jellyshare-sequence-" + Guid.NewGuid().ToString("N"));
    private readonly Source _source = new();
    private readonly Home _home;

    public CircleSyncSequenceTests() => _home = new Home(Path.Combine(_dir, "circle"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed class Source : ICatalogSource
    {
        public CatalogResult Answer { get; set; } = new CatalogResult.Read([]);

        public Task<CatalogResult> ReadAsync(Member member, CancellationToken ct) => Task.FromResult(Answer);

        public Task<string?> ReadSubtitleAsync(Member member, string itemId, ExternalSubtitle subtitle, CancellationToken ct) =>
            Task.FromResult<string?>(null);
    }

    /// <summary>A Home server in memory: it records each call, and what the Circle folder held when it scanned.</summary>
    private sealed class Home(string circleRoot) : IHomeServer
    {
        private readonly HashSet<string> _libraries = new(StringComparer.Ordinal);

        public List<string> Calls { get; } = [];

        public List<int> StrmsAtScan { get; } = [];

        public List<string> Reprobed { get; } = [];

        public IReadOnlyList<Title> OwnTitles()
        {
            Calls.Add("own titles");
            return [];
        }

        public void RemoveGone() => Calls.Add("remove gone");

        public Task<bool> EnsureLibrariesAsync(IReadOnlyList<CircleLibrary> libraries, CancellationToken ct)
        {
            Calls.Add("libraries");
            var created = libraries.Count(l => _libraries.Add(l.Path)) > 0;
            return Task.FromResult(created);
        }

        public Task ScanAsync(CancellationToken ct)
        {
            Calls.Add("scan");
            StrmsAtScan.Add(Strms());
            return Task.CompletedTask;
        }

        public Task QueueScanAsync(CancellationToken ct)
        {
            Calls.Add("queue scan");
            return Task.CompletedTask;
        }

        public void Reprobe(IReadOnlyList<string> paths)
        {
            Calls.Add("reprobe");
            Reprobed.AddRange(paths);
        }

        public int Strms() => Directory.Exists(circleRoot) ? Directory.GetFiles(circleRoot, "*.strm", SearchOption.AllDirectories).Length : 0;
    }

    private static readonly Member Paul = new("paul", new Uri("http://paul:8096/"), "tp");

    private static readonly Title Dune = new(TitleKind.Movie, "Dune", 2024, new Dictionary<string, string> { ["Tmdb"] = "693134" });

    private CircleSync Sync() => new(_source, Path.Combine(_dir, "circle"), Path.Combine(_dir, "data"), new PlayLinks("http://localhost:8096/", "sec"));

    private Task<SyncReport> Run() => Sync().RunAsync(_home, [Paul], CancellationToken.None);

    [Fact]
    public async Task A_first_Sync_creates_the_libraries_and_queues_a_scan_even_with_no_title()
    {
        await Run();

        Assert.Equal(["own titles", "remove gone", "libraries", "queue scan", "reprobe"], _home.Calls);
    }

    [Fact]
    public async Task A_Sync_that_changes_nothing_scans_nothing()
    {
        _source.Answer = new CatalogResult.Read([new CatalogEntry(Dune, "p1")]);
        await Run();
        _home.Calls.Clear();

        await Run();

        Assert.Equal(["own titles", "remove gone", "libraries", "reprobe"], _home.Calls);
    }

    [Fact]
    public async Task Items_whose_strm_is_gone_are_removed_before_the_scan_sees_the_libraries()
    {
        _source.Answer = new CatalogResult.Read([new CatalogEntry(Dune, "p1")]);
        await Run();
        _home.Calls.Clear();
        _source.Answer = new CatalogResult.Read([]);

        await Run();

        Assert.Equal(["own titles", "remove gone", "libraries", "queue scan", "reprobe"], _home.Calls);
        Assert.Equal(0, _home.Strms());
    }

    [Fact]
    public async Task A_new_title_with_versions_is_scanned_alone_before_its_versions_are_written()
    {
        // In one scan Jellyfin gives a renamed title's watch state to whichever new item it meets first, often a version
        // (measured on 12.4): the title's own .strm must be scanned alone first.
        _source.Answer = new CatalogResult.Read([new CatalogEntry(Dune, "p1", Sources: [new SourceFile("p1", 1920), new SourceFile("p2", 3840)])]);

        var report = await Run();

        Assert.Equal(["own titles", "remove gone", "libraries", "scan", "own titles", "queue scan", "reprobe"], _home.Calls);
        Assert.Equal([1], _home.StrmsAtScan);
        Assert.Equal(3, _home.Strms());
        Assert.Equal(2, report.VersionsAddedAfterScan);
        Assert.True(report.LibrariesCreated);
    }

    [Fact]
    public async Task Titles_whose_stream_changed_are_probed_again_once_the_scan_is_queued()
    {
        _source.Answer = new CatalogResult.Read([new CatalogEntry(Dune, "p1", Media: "h264 1000")]);
        await Run();
        _home.Calls.Clear();
        _source.Answer = new CatalogResult.Read([new CatalogEntry(Dune, "p1", Media: "hevc 1000")]);

        await Run();

        Assert.Equal("reprobe", _home.Calls[^1]);
        Assert.Single(_home.Reprobed);
    }
}
