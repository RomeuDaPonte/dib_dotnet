using System.Globalization;
using System.Net;
using Dib4t.Infrastructure;

namespace Dib4t.Server.Http;

/// <summary>
/// <c>GET /health</c> for the container manager (PLAN.md §12), not for users: <c>200 Healthy</c> when the app runs and
/// its database answers, <c>503 Unhealthy</c> otherwise. Anonymous (no token header in a container probe), plain text,
/// not cached, no details. The image has no <c>curl</c>, so the container's health check runs the app itself as the
/// probe: <c>dotnet Dib4t.Server.dll --health-check</c> (<see cref="ProbeAsync"/>, exit code 0 = healthy).
/// </summary>
public static class HealthEndpoint
{
    public const string Path = "/health";

    /// <summary>The only argument that runs the probe instead of the app.</summary>
    public const string ProbeArgument = "--health-check";

    /// <summary>Longer than the database check's own 5 s, shorter than the container's 10 s health check timeout.</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(8);

    private const int DefaultPort = 3010;

    public static IServiceCollection AddDib4tHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks().AddDatabaseHealthCheck();
        return services;
    }

    public static WebApplication MapDib4tHealth(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapHealthChecks(Path).AllowAnonymous().DisableHttpMetrics();
        return app;
    }

    /// <summary>
    /// The app's own address inside the container: the first port of <c>ASPNETCORE_HTTP_PORTS</c> (the image and the
    /// compose file set 3010) on the loopback interface.
    /// </summary>
    public static Uri LocalAddress(string? httpPorts)
    {
        var first = httpPorts?.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        var port = int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed is > 0 and <= 65535
            ? parsed
            : DefaultPort;
        return new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>Asks <see cref="Path"/> once; writes one line (status and answer, or why there was none) and returns 0 only for 200.</summary>
    public static async Task<int> ProbeAsync(HttpClient client, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(output);
        try
        {
            using var response = await client.GetAsync(new Uri(Path, UriKind.Relative), cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"{(int)response.StatusCode} {body}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK ? 0 : 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            await output.WriteLineAsync($"No answer from {client.BaseAddress}{Path.TrimStart('/')}: {exception.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 1;
        }
    }

    /// <summary>The probe as the container runs it.</summary>
    public static async Task<int> RunProbeAsync()
    {
        using var client = new HttpClient
        {
            BaseAddress = LocalAddress(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")),
            Timeout = ProbeTimeout,
        };
        return await ProbeAsync(client, Console.Out, CancellationToken.None).ConfigureAwait(false);
    }
}
