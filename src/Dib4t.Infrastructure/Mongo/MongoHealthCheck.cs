using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Dib4t.Infrastructure.Mongo;

/// <summary>
/// The database part of <c>/health</c> (PLAN.md §12): the app's MongoDB answers a <c>ping</c> within
/// <see cref="Timeout"/>. <c>ping</c> is driver housekeeping for <see cref="MongoCommandLogger"/>, so the container's
/// probe every 30 s adds nothing to the log store while the database is up. The reason for an unhealthy result stays
/// on the server (logged by the health check service), never in the answer.
/// </summary>
public sealed class MongoHealthCheck(IMongoDatabase database) : IHealthCheck
{
    /// <summary>Well below the driver's 30 s server selection and the container probe's own timeout.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static readonly BsonDocument Ping = new("ping", 1);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            await database.RunCommandAsync<BsonDocument>(Ping, cancellationToken: timeout.Token).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy($"MongoDB did not answer a ping within {Timeout.TotalSeconds:0} s.");
        }
        catch (Exception exception) when (exception is MongoException or TimeoutException)
        {
            return HealthCheckResult.Unhealthy("MongoDB is not reachable.", exception);
        }
    }
}
