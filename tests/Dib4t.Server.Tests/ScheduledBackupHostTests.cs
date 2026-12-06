using Dib4t.Tests.Common;
using Dib4t.Tests.Common.Logging;
using Microsoft.AspNetCore.Hosting;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Dib4t.Server.Tests;

/// <summary>
/// The scheduled backup in the real app (PLAN.md §12): in Production, with no scheduled backup in the folder yet, the
/// app writes one at startup (catch-up, once the startup seed released the database lock) from the real database on mongo:9.0.8; the file is a complete <c>.dibbak</c>
/// of every collection, made by "backup agendado", and the run is logged in the <c>Jobs</c> category.
/// </summary>
public sealed class ScheduledBackupHostTests(AppWithMongo app) : IClassFixture<AppWithMongo>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task In_Production_the_app_catches_up_a_complete_backup_at_startup()
    {
        await app.Database.GetCollection<BsonDocument>("entities").InsertManyAsync(
            [new BsonDocument { { "name", "Cliente agendado" }, { "type", "client" } }, new BsonDocument("name", "Fornecedor")],
            cancellationToken: Cancellation);
        var directory = Directory.CreateTempSubdirectory("dib4t-scheduled-host-");
        try
        {
            await using var host = app.Factory.WithWebHostBuilder(builder => builder
                .UseEnvironment("Production")
                .UseSetting("Jwt:Key", "a-production-like-test-key-0123456789abcdef")
                .UseSetting("Nas:Enabled", "false")
                .UseSetting("LabelPrinter:Enabled", "false")
                .UseSetting("Backup:Directory", directory.FullName)
                .UseSetting("Backup:Schedule:Enabled", "true")
                .UseSetting("Backup:Schedule:BusyRetryInterval", "00:00:00.200")); // the startup seed holds the lock first
            _ = host.Server; // starts the app and its hosted services

            var file = await WaitForBackupAsync(directory, app.LogStorePath);

            file.Name.Should().MatchRegex(@"^dib4t-scheduled-\d{4}-\d\d-\d\dT\d\d-\d\d-\d\d-\d{3}Z\.dibbak$");
            var backup = DibbakFile.Read(file.FullName);
            backup.Header.GetProperty("createdBy").GetString().Should().Be("backup agendado");
            backup.ToSnapshot().DiffFrom(await SnapshotAsync()).Should().BeEmpty("every document of every collection");
            backup.Collections.Select(c => c.Name).Should().Contain(["entities", "prices", "users"]);
            directory.GetFiles().Should().ContainSingle("no partial file is left");

            var rows = await LogStoreFile.WaitForAsync(app.LogStorePath,
                r => r.Any(x => x.Message.StartsWith("Scheduled backup finished: " + file.Name, StringComparison.Ordinal)),
                cancellationToken: Cancellation);
            rows.Should().Contain(r => r.Message.StartsWith("Scheduled backup finished", StringComparison.Ordinal) && r.Category == "Jobs" && r.Level == "Information");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<FileInfo> WaitForBackupAsync(DirectoryInfo directory, string logStorePath)
    {
        for (var i = 0; i < 300; i++)
        {
            if (directory.GetFiles("dib4t-scheduled-*.dibbak") is [var file])
            {
                return file;
            }

            await Task.Delay(100, Cancellation);
        }

        var logs = (await LogStoreFile.ReadAsync(logStorePath, Cancellation)).Where(r => r.Category == "Jobs" || r.Level is "Error" or "Warning").Select(r => $"{r.Level} {r.Category} {r.Message} {r.Exception}");
        throw new TimeoutException($"No scheduled backup in {directory.FullName} after 30 s; log: {string.Join(" | ", logs)}");
    }

    private async Task<DbSnapshot> SnapshotAsync()
    {
        var collections = new Dictionary<string, IEnumerable<BsonDocument>>();
        var names = await (await app.Database.ListCollectionNamesAsync(cancellationToken: Cancellation)).ToListAsync(Cancellation);
        foreach (var name in names.Where(n => !n.StartsWith("system.", StringComparison.Ordinal)))
        {
            collections[name] = await app.Database.GetCollection<BsonDocument>(name).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync(Cancellation);
        }

        return DbSnapshot.From(collections);
    }
}
