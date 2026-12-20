using System.Net;
using System.Text;
using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>The add-a-friend wizard: the Circle account made for a friend, and the check of a friend's address.</summary>
public class CircleAccountTests
{
    [Theory]
    [InlineData("Paul", "circle-paul")]
    [InlineData("Marie-Hélène D.", "circle-marie-helene-d")]
    [InlineData("  ", "circle-friend")]
    public void The_account_is_named_after_the_friend(string friend, string expected) =>
        Assert.Equal(expected, CircleAccount.UserName(friend));

    [Fact]
    public void Passwords_are_long_random_and_easy_to_copy()
    {
        var a = CircleAccount.NewPassword();
        var b = CircleAccount.NewPassword();

        Assert.NotEqual(a, b);
        Assert.Equal(24, a.Length);
        Assert.Matches("^[A-Za-z0-9]+$", a);
    }

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request));
    }

    private static Task<ServerProbe> Probe(Func<HttpRequestMessage, HttpResponseMessage> answer) =>
        new MemberClient(new HttpClient(new Server(answer)), "dev").ProbeAsync(new Uri("http://paul:8096/"), CancellationToken.None);

    [Fact]
    public async Task A_jellyfin_at_the_address_gives_its_name_and_version()
    {
        string? asked = null;
        var probe = await Probe(r =>
        {
            asked = r.RequestUri!.AbsolutePath;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ServerName":"Paul's server","Version":"12.4.0","Id":"x"}""", Encoding.UTF8, "application/json"),
            };
        });

        Assert.Equal(new ServerProbe(true, "Paul's server", "12.4.0", null), probe);
        Assert.Equal("/System/Info/Public", asked);
    }

    [Fact]
    public async Task No_answer_says_why()
    {
        var probe = await Probe(_ => throw new HttpRequestException("Connection refused"));

        Assert.False(probe.Answers);
        Assert.Contains("Connection refused", probe.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Something_that_is_not_jellyfin_is_not_taken_for_one()
    {
        var probe = await Probe(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>router</html>", Encoding.UTF8, "text/html") });

        Assert.False(probe.Answers);
        Assert.NotNull(probe.Reason);
    }
}
