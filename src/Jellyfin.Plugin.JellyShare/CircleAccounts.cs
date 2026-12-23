using JellyShare.Core;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>
/// The Circle accounts on this Home server (circle-*): makes one for a friend, restricted to the permissions in
/// CircleAccount.Granted, and finds the ones whose permissions differ, which a Jellyfin upgrade can cause by adding
/// a permission that is on by default.
/// </summary>
public sealed class CircleAccounts
{
    private const string Prefix = "circle-";

    private readonly IUserManager _users;
    private readonly ILogger<CircleAccounts> _log;

    public CircleAccounts(IUserManager users, ILogger<CircleAccounts> log)
    {
        _users = users;
        _log = log;
    }

    /// <summary>A Circle account made for a friend; the password is shown once and never kept.</summary>
    public sealed record Made(string UserName, string Password);

    /// <summary>The account name for this friend, or null if a user of that name already exists.</summary>
    public string? FreeName(string friend)
    {
        var name = CircleAccount.UserName(friend);
        return _users.GetUserByName(name) is null ? name : null;
    }

    /// <summary>The users that can log in here. A disabled Circle account shares nothing: that is how a friend is cut off.</summary>
    public IReadOnlyList<string> EnabledUserNames() =>
        _users.GetUsers().Where(u => !_users.GetUserDto(u, null).Policy.IsDisabled).Select(u => u.Username).ToList();

    /// <summary>Gives the friend's Circle account a new password, for one that was lost; null when there is no such account.</summary>
    public async Task<Made?> NewPasswordAsync(string friend)
    {
        if (_users.GetUserByName(CircleAccount.UserName(friend)) is not { } user)
        {
            return null;
        }

        var password = CircleAccount.NewPassword();
        await _users.ChangePassword(user.Id, password).ConfigureAwait(false);
        _log.LogInformation("Jelly Share: gave the Circle account {User} a new password", user.Username);
        return new Made(user.Username, password);
    }

    /// <summary>
    /// Makes the friend's Circle account: a hidden user that can read these libraries and play under the cap, and
    /// nothing else. A new Jellyfin user has no password and may read every library: it is restricted first, checked,
    /// then given its password, and deleted if anything fails, so no open account is ever left behind.
    /// </summary>
    public async Task<Made> CreateAsync(string friend, Guid[] libraries, int bitrateCap)
    {
        var name = CircleAccount.UserName(friend);
        var user = await _users.CreateUserAsync(name).ConfigureAwait(false);
        try
        {
            var policy = _users.GetUserDto(user, null).Policy;
            CircleAccount.Restrict(policy); // every permission off, a future Jellyfin's new ones included, but the granted ones
            policy.EnabledFolders = libraries;
            policy.EnableContentDeletionFromFolders = [];
            policy.EnabledChannels = [];
            policy.RemoteClientBitrateLimit = bitrateCap; // over the cap, the owner's server transcodes
            await _users.UpdatePolicyAsync(user.Id, policy).ConfigureAwait(false);

            var saved = _users.GetUserDto(_users.GetUserById(user.Id)!, null).Policy;
            if (CircleAccount.Deviations(saved) is { Count: > 0 } wrong)
            {
                throw new InvalidOperationException("Jellyfin did not keep the Circle account's permissions: " + string.Join(", ", wrong));
            }

            var password = CircleAccount.NewPassword();
            await _users.ChangePassword(user.Id, password).ConfigureAwait(false);
            _log.LogInformation("Jelly Share: made the Circle account {User} ({Libraries} libraries, cap {Cap} bit/s)", name, libraries.Length, bitrateCap);
            return new Made(name, password);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Jelly Share: could not set up the Circle account {User}; deleting it", name);
            await _users.DeleteUserAsync(user.Id).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Warns about each Circle account whose permissions differ from what CreateAsync sets. Nothing is changed: an
    /// owner may have widened one on purpose.
    /// </summary>
    public void WarnAboutDeviations()
    {
        foreach (var user in _users.GetUsers().Where(u => u.Username.StartsWith(Prefix, StringComparison.Ordinal)).ToList())
        {
            if (CircleAccount.Deviations(_users.GetUserDto(user, null).Policy) is { Count: > 0 } wrong)
            {
                _log.LogWarning("Jelly Share: the Circle account {User} has permissions that differ from a Circle account's: {Permissions}", user.Username, string.Join(", ", wrong));
            }
        }
    }
}
