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

    /// <summary>Stands for Jellyfin's user policy: a new user starts with most permissions on.</summary>
    private sealed class Policy
    {
        public bool IsAdministrator { get; set; }

        public bool IsHidden { get; set; }

        public bool EnableAllFolders { get; set; } = true;

        public bool EnableRemoteAccess { get; set; } = true;

        public bool EnableMediaPlayback { get; set; } = true;

        public bool EnablePublicSharing { get; set; } = true;

        /// <summary>A permission a later Jellyfin adds, on by default: the plugin has never heard of it.</summary>
        public bool EnableSomethingNew { get; set; } = true;

        public bool IsReadOnly => true;

        public int RemoteClientBitrateLimit { get; set; } = 7;

        public GroupAccess SyncPlayAccess { get; set; } = GroupAccess.CreateAndJoinGroups;
    }

    private enum GroupAccess
    {
        CreateAndJoinGroups,
        JoinGroups,
        None,
    }

    [Fact]
    public void Restricting_turns_off_every_permission_but_the_granted_ones_even_unknown_ones()
    {
        var policy = new Policy();

        CircleAccount.Restrict(policy);

        Assert.False(policy.IsAdministrator);
        Assert.True(policy.IsHidden);
        Assert.False(policy.EnableAllFolders);
        Assert.True(policy.EnableRemoteAccess);
        Assert.True(policy.EnableMediaPlayback);
        Assert.False(policy.EnablePublicSharing);
        Assert.False(policy.EnableSomethingNew);
        Assert.Equal(GroupAccess.None, policy.SyncPlayAccess);
        Assert.Equal(7, policy.RemoteClientBitrateLimit); // not a permission switch: the caller sets it
        Assert.Empty(CircleAccount.Deviations(policy));
    }

    [Fact]
    public void Deviations_name_each_permission_that_differs_from_a_restricted_account()
    {
        var policy = new Policy();
        CircleAccount.Restrict(policy);
        policy.EnableSomethingNew = true;
        policy.EnableRemoteAccess = false;
        policy.SyncPlayAccess = GroupAccess.JoinGroups;

        Assert.Equal(["EnableRemoteAccess off", "EnableSomethingNew on", "SyncPlayAccess JoinGroups"], CircleAccount.Deviations(policy));
    }

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request));
    }

    private static Task<ServerProbe> Probe(Func<HttpRequestMessage, HttpResponseMessage> answer) =>
        new MemberClient(new HttpClient(new Server(answer)), "dev").ProbeAsync(new Uri("http://paul:8096/"), CancellationToken.None);

    private sealed class Silent : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("never reached");
        }
    }

    [Fact]
    public async Task An_address_that_never_answers_is_given_up_with_a_reason()
    {
        var client = new MemberClient(new HttpClient(new Silent()), "dev") { ProbePatience = TimeSpan.FromMilliseconds(50) };

        var probe = await client.ProbeAsync(new Uri("http://paul:8096/"), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(probe.Answers);
        Assert.StartsWith("no answer after", probe.Reason, StringComparison.Ordinal);
    }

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
