using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

public sealed class StrmFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "jellyshare-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData("/data/circle/Movies/A (2020)/A (2020).strm", true)]
    [InlineData("/data/circle", true)]
    [InlineData("/data/circle/", true)]
    [InlineData("/data/circle-old/Movies/A.strm", false)] // a neighbour folder whose name starts the same
    [InlineData("/data/movies/A.mkv", false)]
    [InlineData(null, false)]
    public void A_path_is_inside_the_Circle_folder_only_under_it(string? path, bool inside) =>
        Assert.Equal(inside, StrmFolder.IsInside("/data/circle", path));

    [Fact]
    public void Writes_adds_updates_and_removes_only_strm_files()
    {
        StrmFolder.Apply(_root, new Dictionary<string, string> { ["movies/A/A.strm"] = "u1", ["movies/B/B.strm"] = "u2" });
        File.WriteAllText(Path.Combine(_root, "movies/B/B.nfo"), "not ours");

        var changes = StrmFolder.Apply(_root, new Dictionary<string, string> { ["movies/A/A.strm"] = "u1-new", ["movies/C/C.strm"] = "u3" });

        Assert.Equal(new StrmChanges(Added: 1, Updated: 1, Removed: 1), changes);
        Assert.Equal("u1-new", File.ReadAllText(Path.Combine(_root, "movies/A/A.strm")));
        Assert.False(File.Exists(Path.Combine(_root, "movies/B/B.strm")));
        Assert.True(File.Exists(Path.Combine(_root, "movies/B/B.nfo")), "files the plugin does not own are never deleted");
    }

    [Fact]
    public void Subtitle_files_are_owned_kept_when_listed_and_removed_otherwise()
    {
        StrmFolder.Apply(_root, new Dictionary<string, string> { ["movies/A/A.strm"] = "u" });
        File.WriteAllText(Path.Combine(_root, "movies/A/A.eng.srt"), "keep me");
        File.WriteAllText(Path.Combine(_root, "movies/A/A.fra.srt"), "stale");

        var changes = StrmFolder.Apply(_root, new Dictionary<string, string> { ["movies/A/A.strm"] = "u" }, alsoKeep: ["movies/A/A.eng.srt"]);

        Assert.True(File.Exists(Path.Combine(_root, "movies/A/A.eng.srt")));
        Assert.False(File.Exists(Path.Combine(_root, "movies/A/A.fra.srt")));
        Assert.Equal(1, changes.Removed);
    }

    [Fact]
    public void Second_identical_apply_changes_nothing_and_empty_folders_go_away()
    {
        var wanted = new Dictionary<string, string> { ["shows/X/Season 01/X S01E01.strm"] = "u" };
        StrmFolder.Apply(_root, wanted);
        Assert.False(StrmFolder.Apply(_root, wanted).Any);

        StrmFolder.Apply(_root, new Dictionary<string, string>());
        Assert.False(Directory.Exists(Path.Combine(_root, "shows/X")));
    }

    [Fact]
    public void Refuses_paths_that_escape_the_folder() =>
        Assert.Throws<ArgumentException>(() => StrmFolder.Apply(_root, new Dictionary<string, string> { ["../evil.strm"] = "u" }));
}
