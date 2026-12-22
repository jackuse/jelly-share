using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace JellyShare.Core;

/// <summary>What the add-a-friend wizard needs to make a friend's Circle account on this Home server.</summary>
public static class CircleAccount
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    /// <summary>circle-&lt;friend&gt;, in lower case ASCII letters, digits and dashes.</summary>
    public static string UserName(string friend)
    {
        var plain = new StringBuilder();
        foreach (var ch in friend.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue; // é -> e
            }

            plain.Append(char.IsAsciiLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '-');
        }

        var slug = string.Join('-', plain.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        return "circle-" + (slug.Length == 0 ? "friend" : slug);
    }

    /// <summary>
    /// The only permission switches a Circle account has on: log in from the friend's Home server (any device, from
    /// outside), stay hidden from the login screen, and play, remuxed or transcoded under the Circle bitrate cap.
    /// </summary>
    public static readonly IReadOnlySet<string> Granted = new HashSet<string>(StringComparer.Ordinal)
    {
        "IsHidden",
        "EnableAllDevices",
        "EnableRemoteAccess",
        "EnableMediaPlayback",
        "EnablePlaybackRemuxing",
        "EnableVideoPlaybackTranscoding",
        "EnableAudioPlaybackTranscoding",
    };

    /// <summary>
    /// Sets every permission of a Jellyfin user policy: each switch on if granted, off otherwise, and each access level
    /// (SyncPlayAccess) to None. They are read from the policy itself, so one that a later Jellyfin adds is turned off
    /// too, whatever its default, and no Jellyfin type is named here. Libraries, the bitrate cap and the other fields
    /// are left to the caller.
    /// </summary>
    public static void Restrict(object policy)
    {
        foreach (var p in Switches(policy))
        {
            p.SetValue(policy, Granted.Contains(p.Name));
        }

        foreach (var p in AccessLevels(policy))
        {
            p.SetValue(policy, Enum.Parse(p.PropertyType, "None"));
        }
    }

    /// <summary>
    /// Each permission that differs from a restricted Circle account: "Name on", "Name off", or "Name Level".
    /// </summary>
    public static IReadOnlyList<string> Deviations(object policy) =>
        Switches(policy)
            .Where(p => (bool)p.GetValue(policy)! != Granted.Contains(p.Name))
            .Select(p => p.Name + ((bool)p.GetValue(policy)! ? " on" : " off"))
            .Concat(AccessLevels(policy)
                .Where(p => p.GetValue(policy)!.ToString() != "None")
                .Select(p => $"{p.Name} {p.GetValue(policy)}"))
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IEnumerable<System.Reflection.PropertyInfo> AccessLevels(object policy) =>
        policy.GetType().GetProperties()
            .Where(p => p.PropertyType.IsEnum && p.CanRead && p.CanWrite && p.Name.EndsWith("Access", StringComparison.Ordinal)
                        && Enum.GetNames(p.PropertyType).Contains("None"));

    private static IEnumerable<System.Reflection.PropertyInfo> Switches(object policy) =>
        policy.GetType().GetProperties()
            .Where(p => p.PropertyType == typeof(bool) && p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                        && (p.Name.StartsWith("Enable", StringComparison.Ordinal) || p.Name.StartsWith("Is", StringComparison.Ordinal))
                        && p.Name != "IsDisabled");

    /// <summary>24 random letters and digits, without look-alikes (0/O, 1/l/I), for the friend to copy.</summary>
    public static string NewPassword() => RandomNumberGenerator.GetString(Alphabet, 24);
}

/// <summary>What answered at a friend's address: a Jellyfin (its name and version), or nothing and why.</summary>
public sealed record ServerProbe(bool Answers, string? ServerName, string? Version, string? Reason);
