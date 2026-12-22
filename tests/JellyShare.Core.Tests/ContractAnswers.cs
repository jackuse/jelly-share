using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace JellyShare.Core.Tests;

/// <summary>
/// Answers of a real Jellyfin to the calls MemberClient makes, one folder per Jellyfin version under Contract/, one
/// sub-folder per scene (the Circle account the calls were made as), one file per request. <see cref="ContractRecorder"/>
/// writes them by running MemberClient against a live owner; <see cref="Replay"/> serves them back to MemberClient in
/// <see cref="ContractTests"/>. Both name a request's file with <see cref="FileName"/>, so the recorded set is exactly
/// the calls the plugin makes: a new or changed call has no file, and the replay says so.
/// </summary>
public static partial class ContractAnswers
{
    /// <summary>Stands for the Circle account token in every recorded file: the only secret in the answers.</summary>
    public const string Token = "recorded-token";

    public static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "Contract");

    /// <summary>
    /// The file of a request: method, path with Jellyfin ids shortened to "id", and a hash of the method, the full path, the
    /// query without its token and the body. The token and the Authorization header are left out: they differ between a
    /// recording and its replay. The body is in: two PlaybackInfo calls differ by it only, and a changed device profile
    /// changes what the owner answers, so it needs a new recording.
    /// </summary>
    public static string FileName(HttpRequestMessage request)
    {
        var uri = request.RequestUri!;
        var query = string.Join('&', uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.StartsWith("ApiKey=", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("api_key=", StringComparison.OrdinalIgnoreCase)));
        var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
        var key = $"{request.Method} {uri.AbsolutePath}?{query}\n{body}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..8];
        var stem = IdPattern().Replace(uri.AbsolutePath.Trim('/'), "id").Replace('/', '_');
        return $"{request.Method}-{stem}-{hash}.json";
    }

    /// <summary>The request line as recorded, token removed, for whoever reads the file.</summary>
    private static string RequestLine(HttpRequestMessage request) => $"{request.Method} {request.RequestUri!.PathAndQuery}";

    [GeneratedRegex("[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}")]
    private static partial Regex IdPattern();

    private static bool IsText(string? contentType) =>
        contentType is not null && (contentType.Contains("json", StringComparison.OrdinalIgnoreCase) || contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                                    || contentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) || contentType.Contains("subrip", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Passes requests to the live owner and keeps their answers. Text answers are kept whole; a video answer keeps its
    /// status and type only, and reaches MemberClient empty, so a recording never downloads a file.
    /// </summary>
    public sealed class Recorder() : DelegatingHandler(new HttpClientHandler())
    {
        private readonly List<(string Scene, string File, string Request, int Status, string? ContentType, string? Body)> _answers = [];
        private readonly HashSet<string> _secrets = [];

        /// <summary>The scene the next requests belong to.</summary>
        public string Scene { get; set; } = "member";

        /// <summary>A token to replace with <see cref="Token"/> in every file.</summary>
        public void Secret(string token) => _secrets.Add(token);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var file = FileName(request);
            var response = await base.SendAsync(request, ct).ConfigureAwait(false);
            var type = response.Content.Headers.ContentType?.MediaType;
            string? body = null;
            if (IsText(type))
            {
                body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var copy = new StringContent(body, Encoding.UTF8);
                copy.Headers.ContentType = response.Content.Headers.ContentType;
                response.Content = copy;
            }
            else
            {
                response.Content.Dispose();
                response.Content = new ByteArrayContent([]);
                if (type is not null)
                {
                    response.Content.Headers.ContentType = new(type);
                }
            }

            if (_answers.Any(a => a.Scene == Scene && a.File == file && a.Body != body))
            {
                throw new InvalidOperationException($"{file}: two different answers to one request in scene {Scene}");
            }

            _answers.Add((Scene, file, RequestLine(request), (int)response.StatusCode, type, body));
            return response;
        }

        /// <summary>Writes every answer under Contract/version, replacing what an earlier recording left there.</summary>
        public void Save(string version, IReadOnlyDictionary<string, string> ids)
        {
            var dir = Path.Combine(Root(), version);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }

            foreach (var a in _answers)
            {
                Directory.CreateDirectory(Path.Combine(dir, a.Scene));
                var json = new JsonObject
                {
                    ["Request"] = Scrub(a.Request),
                    ["Status"] = a.Status,
                    ["ContentType"] = a.ContentType,
                    ["Body"] = a.Body is null ? null
                        : a.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true && a.Body.Length > 0 ? JsonNode.Parse(Scrub(a.Body))
                        : Scrub(a.Body),
                };
                File.WriteAllText(Path.Combine(dir, a.Scene, a.File), json.ToJsonString(Indented) + "\n");
            }

            File.WriteAllText(Path.Combine(dir, "ids.json"), JsonSerializer.Serialize(new SortedDictionary<string, string>(ids.ToDictionary()), Indented) + "\n");
        }

        private string Scrub(string text) => _secrets.Aggregate(text, (t, s) => t.Replace(s, Token, StringComparison.Ordinal));

        private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    }

    /// <summary>Answers as the recorded owner did in one scene. A request with no recorded answer is listed in Missing and gets a 404.</summary>
    public sealed class Replay(string version, string scene) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public List<string> Missing { get; } = [];

        public static IReadOnlyDictionary<string, string> Ids(string version) =>
            JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Root(), version, "ids.json")))!;

        /// <summary>The recorded answer to a request, for a test that checks what the owner said.</summary>
        public JsonElement Answer(HttpRequestMessage request) =>
            JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), version, scene, FileName(request)))).RootElement;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.PathAndQuery);
            var file = Path.Combine(Root(), version, scene, FileName(request));
            if (!File.Exists(file))
            {
                Missing.Add(RequestLine(request));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var answer = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
            var type = answer.GetProperty("ContentType").GetString();
            var body = answer.GetProperty("Body");
            HttpContent content = body.ValueKind switch
            {
                JsonValueKind.Null => new ByteArrayContent([]),
                JsonValueKind.String => new StringContent(body.GetString()!, Encoding.UTF8),
                _ => new StringContent(body.GetRawText(), Encoding.UTF8),
            };
            content.Headers.ContentType = type is null ? null : new(type);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)answer.GetProperty("Status").GetInt32()) { Content = content });
        }
    }
}
