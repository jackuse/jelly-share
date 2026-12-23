namespace JellyShare.Core;

/// <summary>
/// The Jellyfin app for Android phones. Its integrated player takes a stream made by the server only as HLS, and the app
/// closes on anything else (QueueManager.createVideoMediaSource, seen in 2.7.3). For a Remote title the device could
/// play as is, Jellyfin answers with a plain HTTP stream.
/// </summary>
public static class AndroidPhone
{
    private const string ClientName = "Jellyfin for Android";

    /// <summary>What Jellyfin adds for users forced through the server: a full re-encoding whenever the stream is HLS.</summary>
    private const string NoCopy = "&allowVideoStreamCopy=false&allowAudioStreamCopy=false";

    /// <summary>Whether a client, by the name it gives Jellyfin, is that app.</summary>
    public static bool Is(string? client) => string.Equals(client, ClientName, StringComparison.Ordinal);

    /// <summary>Lets the server copy the video and audio into the HLS stream instead of re-encoding them.</summary>
    public static string AllowCopy(string transcodingUrl) => transcodingUrl.Replace(NoCopy, string.Empty, StringComparison.Ordinal);
}
