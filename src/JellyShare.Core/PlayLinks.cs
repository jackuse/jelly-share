using System.Security.Cryptography;
using System.Text;

namespace JellyShare.Core;

/// <summary>
/// The Play URLs written in .strm files and in rewritten HLS playlists, which only this Home server fetches.
/// They carry a per-install secret: a loopback caller is not enough proof, since a reverse proxy or
/// `tailscale serve` on the same host makes every outside client arrive from loopback.
/// </summary>
public sealed class PlayLinks
{
    private readonly string _base;
    private readonly string _secret;

    public PlayLinks(string playbackBaseUrl, string secret)
    {
        _base = $"{playbackBaseUrl.TrimEnd('/')}/{CircleSync.PlayRoute}";
        _secret = secret;
    }

    /// <summary>Name of the query parameter that carries the secret.</summary>
    public const string SecretParameter = "s";

    /// <summary>A new random secret, for a fresh install.</summary>
    public static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>A URL that plays nothing and only says whether this base and secret are accepted.</summary>
    public string Try() => $"{_base}?{SecretParameter}={Uri.EscapeDataString(_secret)}";

    public string Title(string key) => $"{_base}/{key}?{SecretParameter}={Uri.EscapeDataString(_secret)}";

    /// <summary>The Play URL of one version of a title: that Member's Copy and that file, with no fallback.</summary>
    public string Version(string key, TitleVersion v) =>
        $"{_base}/{key}?c={Uri.EscapeDataString(v.Copy.Member)}&i={Uri.EscapeDataString(v.Copy.ItemId)}&v={Uri.EscapeDataString(v.SourceId)}&{SecretParameter}={Uri.EscapeDataString(_secret)}";

    public string Segment(string key, string fileName, string member, string path) =>
        $"{_base}/{key}/segment/{fileName}?m={Uri.EscapeDataString(member)}&p={Uri.EscapeDataString(path)}&{SecretParameter}={Uri.EscapeDataString(_secret)}";

    /// <summary>True when <paramref name="given"/> is this install's secret (compared in constant time).</summary>
    public bool Accepts(string? given) =>
        _secret.Length > 0 && given is not null
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(_secret));
}
