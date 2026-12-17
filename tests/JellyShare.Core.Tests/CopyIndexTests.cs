using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

public sealed class CopyIndexTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jellyshare-index-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Round_trips_copies_per_remote_title()
    {
        CopyIndex.Write(_dir, [new RemoteTitle("movie-tmdb-1", TitleKind.Movie, "movies/x.strm", [new Copy("lea", "l1"), new Copy("paul", "p1")])]);

        var index = CopyIndex.Load(_dir);

        Assert.Equal([new Copy("lea", "l1"), new Copy("paul", "p1")], index["movie-tmdb-1"]);
    }

    [Fact]
    public void Missing_index_is_empty() => Assert.Empty(CopyIndex.Load(_dir));
}
