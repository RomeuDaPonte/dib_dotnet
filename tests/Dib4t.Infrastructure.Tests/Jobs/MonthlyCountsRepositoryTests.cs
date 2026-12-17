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

    [Fact]
    public async Task Jobs_are_counted_by_the_client_of_their_budget_in_the_range()
    {
        var database = Database();
        ObjectId metal = ObjectId.GenerateNewId(), cortica = ObjectId.GenerateNewId();
        ObjectId metalBudget = ObjectId.GenerateNewId(), metalRevision = ObjectId.GenerateNewId(), corticaBudget = ObjectId.GenerateNewId(), noClient = ObjectId.GenerateNewId();
        await database.GetCollection<BsonDocument>(MongoCollectionNames.Budgets).InsertManyAsync(
        [
            new BsonDocument { { "_id", metalBudget }, { "client", metal } },
            new BsonDocument { { "_id", metalRevision }, { "client", metal } },
            new BsonDocument { { "_id", corticaBudget }, { "client", cortica } },
            new BsonDocument { { "_id", noClient } },
        ], cancellationToken: Cancellation);
        var inYear = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        await database.GetCollection<BsonDocument>(MongoCollectionNames.Jobs).InsertManyAsync(
        [
            new BsonDocument { { "budget", metalBudget }, { "startDate", inYear } },
            new BsonDocument { { "budget", metalRevision }, { "startDate", inYear } },
            new BsonDocument { { "budget", corticaBudget }, { "startDate", inYear } },
            new BsonDocument { { "budget", corticaBudget }, { "startDate", new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc) } },
            new BsonDocument { { "budget", noClient }, { "startDate", inYear } },
            new BsonDocument { { "budget", ObjectId.GenerateNewId() }, { "startDate", inYear } },
        ], cancellationToken: Cancellation);

        var counts = await new MongoJobRepository(database).CountStartedByClientAsync(Boundaries[0], Boundaries[^1], Cancellation);

        counts.Should().BeEquivalentTo(new Dictionary<string, int> { [metal.ToString()] = 2, [cortica.ToString()] = 1 });
    }

    [Fact]
    public async Task New_budgets_are_counted_by_client_in_the_range()
    {
        var database = Database();
        ObjectId metal = ObjectId.GenerateNewId(), cortica = ObjectId.GenerateNewId();
        var inYear = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        await database.GetCollection<BsonDocument>(MongoCollectionNames.Budgets).InsertManyAsync(
        [
            new BsonDocument { { "client", metal }, { "revision", 0 }, { "date", inYear } },
            new BsonDocument { { "client", metal }, { "revision", 1 }, { "date", inYear } },
            new BsonDocument { { "client", metal }, { "revision", 0 }, { "date", inYear } },
            new BsonDocument { { "client", cortica }, { "revision", 0 }, { "date", inYear } },
            new BsonDocument { { "client", cortica }, { "revision", 0 }, { "date", new DateTime(2025, 12, 31, 0, 0, 0, DateTimeKind.Utc) } },
            new BsonDocument { { "revision", 0 }, { "date", inYear } },
        ], cancellationToken: Cancellation);

        var counts = await new MongoBudgetRepository(database).CountNewByClientAsync(Boundaries[0], Boundaries[^1], Cancellation);

        counts.Should().BeEquivalentTo(new Dictionary<string, int> { [metal.ToString()] = 2, [cortica.ToString()] = 1 });
    }

    private static BsonDocument Job(DateTime startDate) => new("startDate", startDate);

    private static BsonDocument Budget(int revision, DateTime date) => new() { { "revision", revision }, { "date", date } };

    private IMongoDatabase Database()
    {
        MongoMappings.Register();
        return mongo.NewDatabase();
    }
}
