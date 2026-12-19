namespace JellyShare.Core;

/// <summary>
/// How the Home server reaches its own playback endpoint: the base of the URL in every .strm file. Only the server
/// fetches it, over loopback, so it follows the server's own HTTP port and base URL unless an address is set by hand.
/// </summary>
public static class PlaybackAddress
{
    public static string Resolve(string? configured, int httpPort, string? baseUrl)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim().TrimEnd('/');
        }

        var path = (baseUrl ?? string.Empty).Trim('/');
        return $"http://localhost:{httpPort}" + (path.Length > 0 ? "/" + path : string.Empty);
    }
}
