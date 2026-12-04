using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Dib4t.Tests.Common;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Dib4t.ImportCompatibility.Tests;

/// <summary>
/// Phase 6 performance check (PLAN.md §10): the job reads on the imported production backup (1,118 jobs, 3,397
/// budgets, only the <c>_id_</c> indexes the legacy database has). For each read: server time (p50/p95 over
/// <see cref="Samples"/> requests through the in-memory server), answer size, and from the MongoDB profiler the
/// commands one request sends and the documents they examine. Writes <c>TestResults/perf/job-reads.md</c>.
/// Opt-in, not part of <c>tools/verify.sh</c> (~1 min): <c>DIB4T_PERF=1 dotnet test --project
/// tests/Dib4t.ImportCompatibility.Tests --filter-class '*JobReadsPerformanceTests'</c>.
/// </summary>
public sealed class JobReadsPerformanceTests(AppWithMongo app, ITestOutputHelper output) : IClassFixture<AppWithMongo>
{
    private const int Samples = 100;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Job_reads_on_the_production_backup()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("DIB4T_PERF") == "1",
            "set DIB4T_PERF=1 to run the job reads performance check (~1 min, TestResults/perf/)");
        var seed = DibbakFile.Read(Fixtures.ProductionBackup).ToSnapshot();
        using var client = app.CreateClient(TestUser.Admin);
        await RestoreAsync(client);

        var jobs = seed.Collections["jobs"];
        var budgets = seed.Collections["budgets"].ToDictionary(b => b["_id"].AsObjectId);
        var lastJob = jobs[^1];
        var lastNumber = budgets[lastJob["budget"].AsObjectId]["budgetNumber"].AsString;
        var withJob = jobs.Select(j => j["budget"]).ToHashSet();
        var noJobNumber = budgets.Values.Last(b => !withJob.Contains(b["_id"])
            && budgets.Values.Where(o => o["budgetNumber"] == b["budgetNumber"]).All(o => !withJob.Contains(o["_id"])))["budgetNumber"].AsString;

        string[] reads =
        [
            "/api/job/getUnfinished",
            "/api/job/getAll",
            "/api/job/getByState/" + Uri.EscapeDataString("Faturada"),
            "/api/job/getByState/" + Uri.EscapeDataString("Montagem"),
            "/api/job/getCounts",
            "/api/job/getById/" + lastJob["_id"],
            "/api/job/getByBudgetNumber/" + lastNumber,
            "/api/job/getByBudgetNumber/" + noJobNumber,
            "/api/job/getByBudgetId/" + lastJob["budget"],
        ];

        var profile = app.Database.GetCollection<BsonDocument>("system.profile");
        var report = new StringBuilder()
            .AppendLine("# Job reads on the production backup")
            .AppendLine()
            .AppendLine(CultureInfo.InvariantCulture, $"{jobs.Count} jobs, {budgets.Count} budgets; {Samples} requests per read after 10 warm-up requests; {Environment.ProcessorCount} CPUs, {Environment.OSVersion}.")
            .AppendLine()
            .AppendLine("| Read | p50 ms | p95 ms | Answer bytes | Mongo commands | Docs examined | Docs returned |")
            .AppendLine("|---|---:|---:|---:|---:|---:|---:|");
        foreach (var read in reads)
        {
            var bytes = 0;
            for (var i = 0; i < 10; i++)
            {
                bytes = (await GetAsync(client, read)).Length;
            }

            var times = new List<double>(Samples);
            for (var i = 0; i < Samples; i++)
            {
                var watch = Stopwatch.StartNew();
                await GetAsync(client, read);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            await app.Database.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 0), cancellationToken: Cancellation);
            await profile.Database.DropCollectionAsync("system.profile", Cancellation);
            await app.Database.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 2), cancellationToken: Cancellation);
            await GetAsync(client, read);
            await app.Database.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 0), cancellationToken: Cancellation);
            var ops = (await profile.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync(Cancellation))
                .Where(p => p["ns"].AsString.Split('.')[^1] is not ("users" or "system")) // the test user's sign-in
                .ToList();
            var examined = ops.Sum(p => p.GetValue("docsExamined", 0).ToInt64());
            var returned = ops.Sum(p => p.GetValue("nreturned", 0).ToInt64());

            times.Sort();
            report.AppendLine(CultureInfo.InvariantCulture,
                $"| `{Uri.UnescapeDataString(read)}` | {Percentile(times, 0.50):F2} | {Percentile(times, 0.95):F2} | {bytes:N0} | {ops.Count} | {examined:N0} | {returned:N0} |");
        }

        // what the largest answer is made of: the bytes of each property of the jobs and of their budgets
        var billed = System.Text.Json.JsonElement.Parse(await GetAsync(client, reads[2]));
        var parts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var job in billed.EnumerateArray())
        {
            foreach (var property in job.EnumerateObject())
            {
                if (property.Name == "budget" && property.Value.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    foreach (var field in property.Value.EnumerateObject())
                    {
                        parts["budget." + field.Name] = parts.GetValueOrDefault("budget." + field.Name) + field.Value.GetRawText().Length + field.Name.Length + 4;
                    }
                }
                else
                {
                    parts["job fields"] = parts.GetValueOrDefault("job fields") + property.Value.GetRawText().Length + property.Name.Length + 4;
                }
            }
        }

        report.AppendLine().AppendLine("`getByState/Faturada` by part (UTF-16 characters of the JSON):").AppendLine();
        foreach (var (name, size) in parts.OrderByDescending(p => p.Value).Take(8))
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"- {name}: {size:N0}");
        }

        var path = Path.Combine(Fixtures.Root, "..", "..", "TestResults", "perf", "job-reads.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, report.ToString(), Cancellation);
        output.WriteLine(report.ToString());
    }

    private static double Percentile(List<double> sorted, double p) => sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];

    private static async Task<byte[]> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Cancellation);
        response.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.BadRequest);
        return await response.Content.ReadAsByteArrayAsync(Cancellation);
    }

    private static async Task RestoreAsync(HttpClient client)
    {
        using var content = new ByteArrayContent(await File.ReadAllBytesAsync(Fixtures.ProductionBackup, Cancellation));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var response = await client.PostAsync(new Uri("/api/database/restore", UriKind.Relative), content, Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Cancellation));
    }
}
