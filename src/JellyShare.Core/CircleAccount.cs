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

    /// <summary>24 random letters and digits, without look-alikes (0/O, 1/l/I), for the friend to copy.</summary>
    public static string NewPassword() => RandomNumberGenerator.GetString(Alphabet, 24);
}

/// <summary>What answered at a friend's address: a Jellyfin (its name and version), or nothing and why.</summary>
public sealed record ServerProbe(bool Answers, string? ServerName, string? Version, string? Reason);
