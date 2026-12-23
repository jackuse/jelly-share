using Xunit;

namespace JellyShare.Core.Tests;

public class AndroidPhoneTests
{
    [Theory]
    [InlineData("Jellyfin for Android", true)]
    [InlineData("Jellyfin Android TV", false)]
    [InlineData("Jellyfin Web", false)]
    [InlineData(null, false)]
    public void Only_the_phone_app_is_recognised(string? client, bool expected) =>
        Assert.Equal(expected, AndroidPhone.Is(client));

    [Fact]
    public void The_forced_re_encoding_is_taken_out_and_the_rest_of_the_url_is_kept() =>
        Assert.Equal(
            "/videos/1/master.m3u8?VideoCodec=h264&ApiKey=t&TranscodeReasons=X",
            AndroidPhone.AllowCopy("/videos/1/master.m3u8?VideoCodec=h264&ApiKey=t&allowVideoStreamCopy=false&allowAudioStreamCopy=false&TranscodeReasons=X"));

    [Fact]
    public void A_url_without_it_is_unchanged() =>
        Assert.Equal("/videos/1/master.m3u8?ApiKey=t", AndroidPhone.AllowCopy("/videos/1/master.m3u8?ApiKey=t"));
}
