using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>
/// The Play URLs only this Home server fetches. Loopback alone is not proof of that: a reverse proxy or
/// `tailscale serve` on the same host makes every outside client look like loopback. So they carry a secret.
/// </summary>
public sealed class PlayLinksTests
{
    private static readonly PlayLinks Links = new("http://localhost:8096/", "s3cret");

    [Fact]
    public void Title_url_carries_the_secret() =>
        Assert.Equal("http://localhost:8096/JellyShare/Play/movie-tmdb-1?s=s3cret", Links.Title("movie-tmdb-1"));

    [Fact]
    public void Segment_url_carries_the_secret() =>
        Assert.Equal(
            "http://localhost:8096/JellyShare/Play/movie-tmdb-1/segment/0.ts?m=lea&p=videos%2Fl1%2F0.ts&s=s3cret",
            Links.Segment("movie-tmdb-1", "0.ts", "lea", "videos/l1/0.ts"));

    [Theory]
    [InlineData("s3cret", true)]
    [InlineData("S3CRET", false)]
    [InlineData("s3cre", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Accepts_only_the_exact_secret(string? given, bool accepted) =>
        Assert.Equal(accepted, Links.Accepts(given));

    [Fact]
    public void An_empty_secret_accepts_nothing() =>
        Assert.False(new PlayLinks("http://localhost:8096", "").Accepts(""));
}
