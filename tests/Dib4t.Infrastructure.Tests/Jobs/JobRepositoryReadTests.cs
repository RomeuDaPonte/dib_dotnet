using Dib4t.Application.Budgets;
using Dib4t.Application.Jobs;
using Dib4t.Infrastructure.Mongo;
using Dib4t.Infrastructure.Mongo.Repositories;
using Dib4t.Tests.Common;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Dib4t.Infrastructure.Tests.Jobs;

/// <summary>
/// The job reads of the Phase 6 performance check (PLAN.md §10) on mongo:9.0.8: the board counters in one
/// <c>$facet</c> command count what <c>countDocuments</c> counts for each filter (also for stored states that are
/// missing, <c>null</c>, a number or an array); a single job comes with its budget, client and author in one
/// <c>$lookup</c> command, populated as asked, without the password hash or the lookup fields, and with <c>null</c> for
/// a reference that is gone; a list still populates with one query per collection.
/// </summary>
public sealed class JobRepositoryReadTests(MongoFixture mongo) : IClassFixture<MongoFixture>
{
    private static readonly ObjectId ClientId = ObjectId.Parse("5f1e9a2b3c4d5e6f70820001");
    private static readonly ObjectId UserId = ObjectId.Parse("5f1e9a2b3c4d5e6f70830001");
    private static readonly ObjectId BudgetId = ObjectId.Parse("5f1e9a2b3c4d5e6f70840001");
    private static readonly ObjectId OrphanBudgetId = ObjectId.Parse("5f1e9a2b3c4d5e6f70840002");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_counters_in_one_command_are_the_countDocuments_of_each_filter()
    {
        MongoMappings.Register();
        var database = mongo.NewDatabase();
        var jobs = database.GetCollection<BsonDocument>(MongoCollectionNames.Jobs);
        BsonValue?[] states =
        [
            "Desenvolvimento", "Desenvolvimento", "Em Aprovação", "Maquinação", "Montagem", "Montagem", "Montagem", "Para faturação",
            "Faturada", "Faturada", "Apagada", null, BsonNull.Value, 3, new BsonArray { "Montagem", "Faturada" }, "montagem",
        ];
        await jobs.InsertManyAsync(states.Select(s => s is null ? new BsonDocument() : new BsonDocument("state", s)), cancellationToken: Cancellation);
        JobFilter[] filters =
        [
            JobFilter.NotIn("Faturada", "Apagada"), JobFilter.InState("Desenvolvimento"), JobFilter.InState("Em Aprovação"),
            JobFilter.InState("Aprovado"), JobFilter.InState("Maquinação"), JobFilter.InState("Montagem"), JobFilter.InState("Para faturação"),
            JobFilter.InState("Faturada"), JobFilter.All, new JobFilter(["Montagem", "Faturada"], ["Faturada"]),
        ];

        var counts = await new MongoJobRepository(database).CountAsync(filters, Cancellation);

        var expected = new List<int>();
        foreach (var filter in filters)
        {
            expected.Add((int)await jobs.CountDocumentsAsync(LegacyFilter(filter), cancellationToken: Cancellation));
        }

        counts.Should().Equal(expected);
        counts.Should().Equal(12, 2, 1, 0, 1, 4, 1, 3, 16, 3);
        (await new MongoJobRepository(database).CountAsync([], Cancellation)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_single_job_comes_with_its_budget_client_and_author_in_one_command()
    {
        MongoMappings.Register();
        var database = mongo.NewDatabase();
        await SeedAsync(database);
        var repository = new MongoJobRepository(database);
        var jobId = (await database.GetCollection<BsonDocument>(MongoCollectionNames.Jobs).Find(new BsonDocument("budget", BudgetId)).FirstAsync(Cancellation))["_id"].ToString()!;

        await database.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 2), cancellationToken: Cancellation);
        var full = await repository.FindByIdAsync(jobId, JobPopulation.BudgetClientAndAuthor, Cancellation);
        await database.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 0), cancellationToken: Cancellation);
        var commands = await database.GetCollection<BsonDocument>("system.profile")
            .Find(new BsonDocument("ns", new BsonDocument("$in", new BsonArray(
                new[] { MongoCollectionNames.Jobs, MongoCollectionNames.Budgets, MongoCollectionNames.Entities, MongoCollectionNames.Users }
                    .Select(c => database.DatabaseNamespace.DatabaseName + "." + c))))).ToListAsync(Cancellation);
        commands.Select(c => c["op"].AsString).Should().Equal(["command"], "one aggregate");

        full.Should().NotBeNull();
        full!.Job.Id.Should().Be(jobId);
        full.Job.Extra.Select(e => e.Key).Should().Equal(["isHightPriority"], "the lookup fields are not job fields");
        full.Budget!.Budget.Id.Should().Be(BudgetId.ToString());
        full.Budget.Budget.BudgetNumber.Should().Be("26-0001");
        full.Budget.Client!.Name.Should().Be("Cliente A");
        full.Budget.MadeBy.Should().Be(new BudgetAuthor(UserId.ToString(), "Ana", "ana@example.com", full.Budget.MadeBy!.Roles, "Desenvolvimento", 2));
        full.Budget.MadeBy.Roles.Should().Equal("canSeeObras");

        var withClient = await repository.FindByIdAsync(jobId, JobPopulation.BudgetAndClient, Cancellation);
        (withClient!.Budget!.Client?.Name, withClient.Budget.MadeBy).Should().Be(("Cliente A", null));
        var budgetOnly = await repository.FindByIdAsync(jobId, JobPopulation.Budget, Cancellation);
        (budgetOnly!.Budget!.Budget.ClientId, budgetOnly.Budget.Client, budgetOnly.Budget.MadeBy).Should().Be((ClientId.ToString(), null, null));
        (await repository.FindByIdAsync(ObjectId.GenerateNewId().ToString(), JobPopulation.Budget, Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task A_reference_that_is_gone_populates_null_for_a_single_job_and_in_a_list()
    {
        MongoMappings.Register();
        var database = mongo.NewDatabase();
        await SeedAsync(database);
        var jobs = database.GetCollection<BsonDocument>(MongoCollectionNames.Jobs);
        var budgets = database.GetCollection<BsonDocument>(MongoCollectionNames.Budgets);
        var repository = new MongoJobRepository(database);
        var orphan = (await jobs.Find(new BsonDocument("budget", OrphanBudgetId)).FirstAsync(Cancellation))["_id"].ToString()!;
        var noBudget = (await jobs.Find(new BsonDocument("budget", new BsonDocument("$exists", false))).FirstAsync(Cancellation))["_id"].ToString()!;
        var jobId = (await jobs.Find(new BsonDocument("budget", BudgetId)).FirstAsync(Cancellation))["_id"].ToString()!;

        (await repository.FindByIdAsync(orphan, JobPopulation.BudgetClientAndAuthor, Cancellation))!.Budget.Should().BeNull();
        (await repository.FindByIdAsync(noBudget, JobPopulation.BudgetClientAndAuthor, Cancellation))!.Budget.Should().BeNull();

        await budgets.UpdateOneAsync(new BsonDocument("_id", BudgetId), new BsonDocument("$set", new BsonDocument { { "client", ObjectId.GenerateNewId() }, { "madeBy", ObjectId.GenerateNewId() } }), cancellationToken: Cancellation);
        var read = await repository.FindByIdAsync(jobId, JobPopulation.BudgetClientAndAuthor, Cancellation);
        (read!.Budget!.Budget.Id, read.Budget.Client, read.Budget.MadeBy).Should().Be((BudgetId.ToString(), null, null));

        var list = await repository.ListAsync(JobFilter.All, int.MaxValue, Cancellation);
        list.Select(j => (j.Job.Id, j.Budget?.Budget.Id, j.Budget?.Client)).Should().BeEquivalentTo(
            [(jobId, BudgetId.ToString(), (Dib4t.Domain.Entities.BusinessEntity?)null), (orphan, (string?)null, null), (noBudget, null, null)]);
    }

    /// <summary>A client, an author (with a password hash), a budget of both, a job of it, a job of a budget that is gone and one without a budget.</summary>
    private static async Task SeedAsync(IMongoDatabase database)
    {
        await database.GetCollection<BsonDocument>(MongoCollectionNames.Entities).InsertOneAsync(
            new BsonDocument { { "_id", ClientId }, { "type", "Cliente" }, { "name", "Cliente A" }, { "__v", 0 } }, cancellationToken: Cancellation);
        await database.GetCollection<BsonDocument>(MongoCollectionNames.Users).InsertOneAsync(new BsonDocument
        {
            { "_id", UserId }, { "roles", new BsonArray { "canSeeObras" } }, { "fieldOfCompetencies", "Desenvolvimento" }, { "name", "Ana" },
            { "email", "ana@example.com" }, { "password", "$2a$10$abcdefghijklmnopqrstuv" }, { "__v", 2 },
        }, cancellationToken: Cancellation);
        await database.GetCollection<BsonDocument>(MongoCollectionNames.Budgets).InsertOneAsync(new BsonDocument
        {
            { "_id", BudgetId }, { "revision", 0 }, { "complete", true }, { "client", ClientId }, { "madeBy", UserId }, { "descriptive", "Molde" },
            { "budgetNumber", "26-0001" }, { "paymentMethod", "30 dias" }, { "__v", 0 },
        }, cancellationToken: Cancellation);
        await database.GetCollection<BsonDocument>(MongoCollectionNames.Jobs).InsertManyAsync(
        [
            new BsonDocument { { "state", "Montagem" }, { "budget", BudgetId }, { "isHightPriority", true }, { "__v", 0 } },
            new BsonDocument { { "state", "Montagem" }, { "budget", OrphanBudgetId }, { "__v", 0 } },
            new BsonDocument { { "state", "Montagem" }, { "__v", 0 } },
        ], cancellationToken: Cancellation);
    }

    /// <summary>The filter the legacy <c>Job.find(…).countDocuments()</c> sends.</summary>
    private static BsonDocument LegacyFilter(JobFilter filter)
    {
        var conditions = new BsonArray();
        if (filter.States is { } states)
        {
            conditions.Add(new BsonDocument("state", new BsonDocument("$in", new BsonArray(states))));
        }

        if (filter.Excluded is { } excluded)
        {
            conditions.Add(new BsonDocument("state", new BsonDocument("$nin", new BsonArray(excluded))));
        }

        return conditions.Count == 0 ? [] : new BsonDocument("$and", conditions);
    }
}
