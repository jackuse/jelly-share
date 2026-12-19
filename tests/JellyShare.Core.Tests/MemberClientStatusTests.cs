using System.Net;
using System.Text;
using JellyShare.Core;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>How MemberClient turns what a Home server answered into a Member status.</summary>
public class MemberClientStatusTests
{
    private sealed class Answer(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond());
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("Connection refused");
    }

    private static readonly Member Paul = new("paul", new Uri("http://paul:8096/"), "tok");

    private static Task<CatalogResult> Read(HttpMessageHandler handler) =>
        new MemberClient(new HttpClient(handler), "dev").ReadAsync(Paul, CancellationToken.None);

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Refused_circle_account_is_revoked(HttpStatusCode code) =>
        Assert.IsType<CatalogResult.Revoked>(await Read(new Answer(() => new HttpResponseMessage(code))));

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Server_errors_are_offline(HttpStatusCode code) =>
        Assert.IsType<CatalogResult.Offline>(await Read(new Answer(() => new HttpResponseMessage(code))));

    [Fact]
    public async Task No_answer_is_offline() => Assert.IsType<CatalogResult.Offline>(await Read(new Unreachable()));

    [Fact]
    public async Task Unreadable_answer_is_offline() =>
        Assert.IsType<CatalogResult.Offline>(await Read(new Answer(() =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>captive portal</html>", Encoding.UTF8, "application/json") })));

    [Fact]
    public async Task Cancellation_is_not_mistaken_for_offline()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new MemberClient(new HttpClient(new Unreachable()), "dev").ReadAsync(Paul, cts.Token));
    }

    private static Task<MarkersResult> Markers(HttpMessageHandler handler) =>
        new MemberClient(new HttpClient(handler), "dev").ReadMarkersAsync(Paul, "i1", CancellationToken.None);

    [Fact]
    public async Task An_owner_without_the_markers_api_has_no_markers() =>
        Assert.Empty(Assert.IsType<MarkersResult.Read>(await Markers(new Answer(() => new HttpResponseMessage(HttpStatusCode.NotFound)))).Markers);

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Markers_that_cannot_be_read_are_unavailable(HttpStatusCode code) =>
        Assert.IsType<MarkersResult.Unavailable>(await Markers(new Answer(() => new HttpResponseMessage(code))));

    [Fact]
    public async Task Markers_of_an_unreachable_owner_are_unavailable() =>
        Assert.IsType<MarkersResult.Unavailable>(await Markers(new Unreachable()));
}
