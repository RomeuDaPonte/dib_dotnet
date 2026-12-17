using Dib4t.Infrastructure.Mongo;
using Dib4t.Infrastructure.Mongo.Repositories;
using Dib4t.Tests.Common;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Dib4t.Infrastructure.Tests.Jobs;

/// <summary>The dashboard's line chart on mongo:9.0.8: jobs by <c>startDate</c> and new budgets by <c>date</c>, per interval.</summary>
public sealed class MonthlyCountsRepositoryTests(MongoFixture mongo) : IClassFixture<MongoFixture>
{
    private static readonly DateTime[] Boundaries =
    [
        new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
        new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc),
        new(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
    ];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Jobs_are_counted_by_startDate_interval_with_empty_intervals_and_odd_values_left_out()
    {
        var database = Database();
        await database.GetCollection<BsonDocument>(MongoCollectionNames.Jobs).InsertManyAsync(
        [
            Job(new DateTime(2025, 12, 31, 23, 59, 59, DateTimeKind.Utc)),
            Job(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            Job(new DateTime(2026, 1, 31, 12, 0, 0, DateTimeKind.Utc)),
            Job(new DateTime(2026, 3, 31, 23, 59, 59, DateTimeKind.Utc)),
            Job(new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc)),
            new BsonDocument("startDate", BsonNull.Value),
            new BsonDocument("startDate", "2026-02-10"),
            new BsonDocument(),
        ], cancellationToken: Cancellation);

        var counts = await new MongoJobRepository(database).CountStartedByIntervalAsync(Boundaries, Cancellation);

        counts.Should().Equal(2, 0, 1);
    }

    [Fact]
    public async Task Only_new_budgets_are_counted_by_date_interval()
    {
        var database = Database();
        await database.GetCollection<BsonDocument>(MongoCollectionNames.Budgets).InsertManyAsync(
        [
            Budget(0, new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc)),
            Budget(1, new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc)),
            Budget(0, new DateTime(2026, 2, 5, 0, 0, 0, DateTimeKind.Utc)),
            Budget(0, new DateTime(2026, 2, 6, 0, 0, 0, DateTimeKind.Utc)),
            Budget(2, new DateTime(2026, 3, 6, 0, 0, 0, DateTimeKind.Utc)),
            Budget(0, new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        ], cancellationToken: Cancellation);

        var counts = await new MongoBudgetRepository(database).CountNewByIntervalAsync(Boundaries, Cancellation);

        counts.Should().Equal(1, 2, 0);
    }

    private static BsonDocument Job(DateTime startDate) => new("startDate", startDate);

    private static BsonDocument Budget(int revision, DateTime date) => new() { { "revision", revision }, { "date", date } };

    private IMongoDatabase Database()
    {
        MongoMappings.Register();
        return mongo.NewDatabase();
    }
}
