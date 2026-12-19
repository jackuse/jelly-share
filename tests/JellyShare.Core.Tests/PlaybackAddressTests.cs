using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>How the Home server reaches its own playback endpoint (the URL written in every .strm).</summary>
public sealed class PlaybackAddressTests
{
    [Fact]
    public void Default_port_and_no_base_url() =>
        Assert.Equal("http://localhost:8096", PlaybackAddress.Resolve(null, 8096, ""));

    [Fact]
    public void Follows_the_server_http_port() =>
        Assert.Equal("http://localhost:8099", PlaybackAddress.Resolve("", 8099, null));

    [Theory]
    [InlineData("jellyfin")]
    [InlineData("/jellyfin")]
    [InlineData("/jellyfin/")]
    public void Includes_the_server_base_url(string baseUrl) =>
        Assert.Equal("http://localhost:8096/jellyfin", PlaybackAddress.Resolve(null, 8096, baseUrl));

    [Fact]
    public void An_explicit_address_wins_without_its_trailing_slash() =>
        Assert.Equal("http://127.0.0.1:9000/jf", PlaybackAddress.Resolve(" http://127.0.0.1:9000/jf/ ", 8096, "/other"));
}
