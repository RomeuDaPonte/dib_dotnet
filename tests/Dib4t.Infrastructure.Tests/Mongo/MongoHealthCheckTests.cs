using System.Diagnostics;
using Dib4t.Infrastructure.Mongo;
using Dib4t.Tests.Common;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Driver;

namespace Dib4t.Infrastructure.Tests.Mongo;

/// <summary>The database part of <c>/health</c> (PLAN.md §12): a ping on the app's database, unhealthy within 5 s.</summary>
public sealed class MongoHealthCheckTests(MongoFixture mongo) : IClassFixture<MongoFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_database_that_answers_is_healthy()
    {
        var result = await CheckAsync(mongo.NewDatabase());

        result.Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task A_database_that_cannot_be_reached_is_unhealthy_with_the_reason()
    {
        var client = new MongoClient("mongodb://127.0.0.1:1/dib4t?retryWrites=false&serverSelectionTimeoutMS=500");

        var result = await CheckAsync(client.GetDatabase("dib4t"));

        result.Status.Should().Be(HealthStatus.Unhealthy);
        result.Description.Should().Be("MongoDB is not reachable.");
        result.Exception.Should().NotBeNull();
    }

    [Fact]
    public async Task A_database_that_does_not_answer_is_unhealthy_after_5_seconds_not_after_the_driver_s_30()
    {
        var client = new MongoClient("mongodb://127.0.0.1:1/dib4t?retryWrites=false"); // driver default: 30 s server selection
        var watch = Stopwatch.StartNew();

        var result = await CheckAsync(client.GetDatabase("dib4t"));

        result.Status.Should().Be(HealthStatus.Unhealthy);
        result.Description.Should().Be("MongoDB did not answer a ping within 5 s.");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15));
    }

    private static Task<HealthCheckResult> CheckAsync(IMongoDatabase database)
    {
        var check = new MongoHealthCheck(database);
        var context = new HealthCheckContext { Registration = new HealthCheckRegistration("mongo", check, failureStatus: null, tags: null) };
        return check.CheckHealthAsync(context, Cancellation);
    }
}
