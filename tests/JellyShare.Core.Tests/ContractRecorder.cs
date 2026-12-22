using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>Runs only when tests/matrix.sh records a Jellyfin version: JELLYSHARE_RECORD_VERSION names it.</summary>
public sealed class RecordingFactAttribute : FactAttribute
{
    public RecordingFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("JELLYSHARE_RECORD_VERSION")))
        {
            Skip = "records a live Jellyfin: run by tests/matrix.sh";
        }
    }
}

/// <summary>
/// Records the HTTP contract: MemberClient makes its calls to a live owner, server C of the test environment as
/// tests/contract/prepare.py leaves it, and every answer is saved for <see cref="ContractTests"/>. Each scene is a
/// Circle account: "member" (no cap), "capped" (a cap every title is over), "revoked" (a token the owner refuses).
/// </summary>
public sealed class ContractRecorder
{
    private static string Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : throw new InvalidOperationException($"{name} is not set");

    [RecordingFact]
    public async Task Record()
    {
        var owner = new Uri(Env("JELLYSHARE_RECORD_OWNER"));
        var password = Env("JELLYSHARE_RECORD_PASSWORD");
        var recorder = new ContractAnswers.Recorder();
        var client = new MemberClient(new HttpClient(recorder), "jellyshare-contract");
        var ct = CancellationToken.None;
        var ids = new Dictionary<string, string>();

        // member: the wizard's address check, the login, the Catalog, both ways of playing raw, a subtitle, a marker.
        var probe = await client.ProbeAsync(owner, ct);
        Assert.True(probe.Answers, probe.Reason);
        ids["Server"] = probe.Version!;
        var member = await LogInAsync(client, recorder, owner, "circle-contract", password);
        var read = Assert.IsType<CatalogResult.Read>(await client.ReadAsync(member, ct));
        var movie = Assert.Single(read.Entries, e => e.Title.Name == "Tears of Steel");
        var episode3 = Assert.Single(read.Entries, e => e is { Title.Season: 1, Title.Episode: 3 });
        var versions = Assert.Single(read.Entries, e => e.Title.ProviderIds.GetValueOrDefault("Tmdb") == "424242"); // its name is whatever TMDB says
        Assert.Equal(2, versions.Sources!.Count); // prepare.py made two files of it
        var subtitle = Assert.Single(versions.Subtitles ?? []);
        (ids["Movie"], ids["Episode3"], ids["Versions"], ids["SecondVersion"]) = (movie.ItemId, episode3.ItemId, versions.ItemId, versions.Sources[1].Id);

        await using (var raw = Assert.IsType<CopyOpen.Opened>(await client.OpenAsync(member, movie.ItemId, "bytes=0-99", ct)).Stream)
        {
        }

        await using (var chosen = Assert.IsType<CopyOpen.Opened>(await client.OpenAsync(member, versions.ItemId, null, ct, versions.Sources[1].Id)).Stream)
        {
        }

        Assert.NotNull(await client.ReadSubtitleAsync(member, versions.ItemId, subtitle, ct));
        Assert.NotEmpty(Assert.IsType<MarkersResult.Read>(await client.ReadMarkersAsync(member, episode3.ItemId, ct)).Markers);

        // capped: the cap read with the Catalog, the owner's transcode followed to its variant playlist, one segment.
        recorder.Scene = "capped";
        var capped = await LogInAsync(client, recorder, owner, "circle-contract-capped", password);
        Assert.NotNull(Assert.IsType<CatalogResult.Read>(await client.ReadAsync(capped, ct)).BitrateCap);
        var hls = Assert.IsType<CopyOpen.Hls>(await client.OpenAsync(capped, movie.ItemId, null, ct));
        var segment = hls.Playlist.Split('\n').First(l => l.Length > 0 && !l.StartsWith('#'));
        await using (var first = Assert.IsType<CopyOpen.Opened>(await client.OpenSegmentAsync(capped, segment, null, ct)).Stream)
        {
        }

        // revoked: what the owner answers to a token it no longer knows.
        recorder.Scene = "revoked";
        Assert.IsType<CatalogResult.Revoked>(await client.ReadAsync(member with { Token = "no-longer-valid" }, ct));

        recorder.Save(Env("JELLYSHARE_RECORD_VERSION"), ids);
    }

    private static async Task<Member> LogInAsync(MemberClient client, ContractAnswers.Recorder recorder, Uri owner, string account, string password)
    {
        var session = await client.AuthenticateAsync(owner, account, password, CancellationToken.None);
        recorder.Secret(session.Token);
        return new Member("carol", owner, session.Token);
    }
}
