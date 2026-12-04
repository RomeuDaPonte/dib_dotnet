using System.Net;
using System.Net.Http.Headers;
using Dib4t.Server.Http;
using Dib4t.SharedKernel.Auth;
using Dib4t.Tests.Common;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Dib4t.Server.Tests;

/// <summary>
/// Security review (PLAN.md §10 Phase 6), "request size limits", on a real Kestrel port (the in-memory test server
/// does not apply Kestrel's limits): no request body over 1 MB, answered with the legacy 413 text; only the restore
/// upload takes more (1 GiB, legacy <c>express.raw({ limit: "1gb" })</c>).
/// </summary>
public sealed class RequestSizeLimitTests(RequestSizeLimitTests.KestrelApp app) : IClassFixture<RequestSizeLimitTests.KestrelApp>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_body_declared_over_1_MB_is_413_before_it_is_sent()
    {
        using var client = app.NewClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/login")
        {
            Content = new ByteArrayContent(new byte[LegacyJsonBody.MaxRequestBodyBytes + 1]),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.ExpectContinue = true; // the server answers before the body is sent: no race with a reset

        using var response = await client.SendAsync(request, Cancellation);

        ((int)response.StatusCode, await response.Content.ReadAsStringAsync(Cancellation)).Should().Be((413, "request entity too large"));
    }

    [Fact]
    public async Task The_restore_upload_may_be_larger_than_1_MB()
    {
        await TestUser.Admin.SaveAsync(app.Inner.Database, Cancellation);
        using var client = app.NewClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/database/restore")
        {
            Content = new ByteArrayContent(new byte[2 * LegacyJsonBody.MaxRequestBodyBytes]), // not a backup: refused, but read
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add(AuthTexts.TokenHeader, TestUser.Admin.TokenFrom(app.Inner.Factory.Services));

        using var response = await client.SendAsync(request, Cancellation);

        response.StatusCode.Should().NotBe(HttpStatusCode.RequestEntityTooLarge).And.NotBe(HttpStatusCode.InternalServerError);
    }

    /// <summary>The app with its own database on a free loopback port.</summary>
    public sealed class KestrelApp : IAsyncLifetime
    {
        public AppWithMongo Inner { get; } = new();

        private Uri _baseAddress = null!;

        public async ValueTask InitializeAsync()
        {
            await Inner.InitializeAsync();
            Inner.Factory.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
            Inner.Factory.StartServer();
            _baseAddress = new Uri(Inner.Factory.Services.GetRequiredService<IServer>().Features
                .Get<IServerAddressesFeature>()!.Addresses.First());
        }

        public HttpClient NewClient() =>
            new(new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromSeconds(30) }) { BaseAddress = _baseAddress };

        public ValueTask DisposeAsync() => Inner.DisposeAsync();
    }
}
