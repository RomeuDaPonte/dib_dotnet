using System.Net;
using Dib4t.Server.Http;
using Dib4t.Tests.Common;
using Dib4t.Tests.Common.Logging;

namespace Dib4t.Server.Tests;

/// <summary>
/// <c>GET /health</c> for the container manager (PLAN.md §12): anonymous, <c>200 Healthy</c> while the database
/// answers, <c>503 Unhealthy</c> (no details) when it does not; the container's probe
/// (<c>dotnet Dib4t.Server.dll --health-check</c>) turns that into its exit code; the probe every 30 s adds no
/// <c>Http</c> entries to the log store.
/// </summary>
public sealed class HealthEndpointTests(AppWithMongo app) : IClassFixture<AppWithMongo>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task With_its_database_the_app_is_healthy_without_a_token()
    {
        using var client = app.Factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), Cancellation);

        ((int)response.StatusCode, await response.Content.ReadAsStringAsync(Cancellation)).Should().Be((200, "Healthy"));
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
    }

    [Fact]
    public async Task Without_its_database_the_app_is_unhealthy_and_says_no_more()
    {
        await using var host = WithoutDatabase();
        using var client = host.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), Cancellation);

        ((int)response.StatusCode, await response.Content.ReadAsStringAsync(Cancellation)).Should().Be((503, "Unhealthy"));
    }

    [Fact]
    public async Task The_probe_exits_0_only_when_the_app_is_healthy()
    {
        await using var unhealthyHost = WithoutDatabase();
        using var healthy = app.Factory.CreateClient();
        using var unhealthy = unhealthyHost.CreateClient();
        using var unreachable = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:1"), Timeout = HealthEndpoint.ProbeTimeout };

        (await ProbeAsync(healthy)).Should().Be((0, "200 Healthy"));
        (await ProbeAsync(unhealthy)).Should().Be((1, "503 Unhealthy"));
        var (exitCode, output) = await ProbeAsync(unreachable);
        exitCode.Should().Be(1);
        output.Should().StartWith("No answer from http://127.0.0.1:1/health: ");
    }

    [Theory]
    [InlineData(null, "http://127.0.0.1:3010/")]
    [InlineData("", "http://127.0.0.1:3010/")]
    [InlineData("3010", "http://127.0.0.1:3010/")]
    [InlineData("8080;3010", "http://127.0.0.1:8080/")]
    [InlineData(" 5000 , 5001", "http://127.0.0.1:5000/")]
    [InlineData("not-a-port", "http://127.0.0.1:3010/")]
    [InlineData("70000", "http://127.0.0.1:3010/")]
    public void The_probe_asks_the_first_port_of_ASPNETCORE_HTTP_PORTS_on_loopback(string? httpPorts, string expected) =>
        HealthEndpoint.LocalAddress(httpPorts).ToString().Should().Be(expected);

    [Fact]
    public async Task Health_requests_are_not_logged_as_Http_entries()
    {
        using var client = app.Factory.CreateClient();
        for (var i = 0; i < 3; i++)
        {
            using var health = await client.GetAsync(new Uri("/health", UriKind.Relative), Cancellation);
            health.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var api = await client.GetAsync(new Uri("/api/account/me", UriKind.Relative), Cancellation); // logged: 401 Warning

        var rows = await LogStoreFile.WaitForAsync(app.LogStorePath,
            r => r.Any(x => x.Category == "Http" && x.Message.StartsWith("HTTP GET /api/account/me", StringComparison.Ordinal)),
            cancellationToken: Cancellation);
        rows.Should().NotContain(r => r.Message.Contains("/health", StringComparison.Ordinal));
    }

    private static async Task<(int ExitCode, string Output)> ProbeAsync(HttpClient client)
    {
        using var output = new StringWriter();
        var exitCode = await HealthEndpoint.ProbeAsync(client, output, Cancellation);
        return (exitCode, output.ToString().TrimEnd());
    }

    /// <summary>The app with a database address nothing listens on (the driver gives up after 0.5 s).</summary>
    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WithoutDatabase() =>
        app.Factory.WithWebHostBuilder(builder => builder
            .UseSetting("Mongo:ConnectionString", "mongodb://127.0.0.1:1/dib4t?retryWrites=false&serverSelectionTimeoutMS=500"));
}
