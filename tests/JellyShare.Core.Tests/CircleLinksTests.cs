using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>
/// Two friends join in steps, each at their own time: one shares first (makes the other's Circle account), the other
/// connects later. Each Home server works out where it stands with every friend from its Members and its users.
/// </summary>
public class CircleLinksTests
{
    private static string[] Describe(string[] members, string[] users) =>
        CircleLinks.Of(members, users)
            .Select(l => $"{l.Friend}: {(l.Shared ? "shared" : "not shared")}, {(l.Connected ? "connected" : "not connected")}")
            .ToArray();

    [Fact]
    public void A_friend_we_shared_with_first_waits_for_us_to_connect() =>
        Assert.Equal(["paul: shared, not connected"], Describe([], ["admin", "circle-paul"]));

    [Fact]
    public void A_Member_without_an_account_here_has_nothing_shared_back() =>
        Assert.Equal(["Paul: not shared, connected"], Describe(["Paul"], ["admin"]));

    [Fact]
    public void Once_both_steps_are_done_there_is_one_entry_for_the_friend() =>
        Assert.Equal(["Paul: shared, connected"], Describe(["Paul"], ["circle-paul"]));

    [Fact]
    public void A_Member_is_matched_to_the_account_the_wizard_would_make_for_them() =>
        Assert.Equal(["Marie-Hélène D.: shared, connected"], Describe(["Marie-Hélène D."], ["Circle-Marie-Helene-D"]));

    [Fact]
    public void Members_come_first_in_their_order_then_the_friends_still_waiting_by_name() =>
        Assert.Equal(
            ["Zoe: not shared, connected", "Paul: shared, connected", "ana: shared, not connected", "lea: shared, not connected"],
            Describe(["Zoe", "Paul"], ["circle-lea", "circle-paul", "circle-ana"]));

    [Fact]
    public void Other_users_are_nobody_in_the_Circle() =>
        Assert.Empty(Describe([], ["admin", "circle", "circle-", "my-circle-paul"]));
}
