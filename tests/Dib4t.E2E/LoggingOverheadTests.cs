using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Dib4t.E2E.Harness;
using Dib4t.Infrastructure.Logging;
using Dib4t.SharedKernel.Auth;
using Dib4t.SharedKernel.Vocabulary;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Testcontainers.MongoDb;

namespace Dib4t.E2E;

/// <summary>
/// The logging overhead check (PLAN.md §3.3 "Budget", §10 Phase 6, C11): the new app twice on the same
/// <c>mongo:9.0.8</c>, each with its own copy of the production backup, once with logging as in production (every API
/// request and Mongo command to the log store, console Warning and up) and once with logging off (every Serilog level
/// above Fatal: nothing reaches a sink, the Mongo event handler and <c>LoggerMessage</c> calls stop at
/// <c>IsEnabled</c>). 20 simulated users send what the pages ask for (jobs board, job and budget details, budgets list,
/// readings, dashboard, entities, a priority change). Two load profiles:
/// <list type="bullet">
/// <item><b>office</b>: each user thinks 0.5–2 s between pages (20 people at work) and its pages go to the two apps in
/// turn, so both are measured in the same seconds (rounds run one after the other drifted by ±3 ms of p95 on the dev
/// machine, more than the budget). p95 request time with logging at most 1 ms above the one without (with a bootstrap
/// 95 % interval in the report), no entry dropped: the §3.3 budget.</item>
/// <item><b>saturation</b>: no think time, about 14 times the office load, one app per round in ABBA order: the peak
/// throughput with logging at least 90 % of the one without (run-to-run noise on the dev machine was ±6 %). Drops are
/// reported, not failed: beyond the §3.3 budget (set at 20 users), the writer (SQLite, 5 indexes, FTS5) falls behind
/// once the CPU is saturated.</item>
/// </list>
/// Then a <b>simulated month</b>: the entries the load run wrote are replayed into a copy of the log store, 50,000 a
/// day (the top of the §3.3 estimate) for 30 days; the file must stay below 75 % of the size guard
/// (<c>Logs:MaxSizeMB</c>, 2048), so the guard never deletes entries younger than the month at that volume. Report: <c>TestResults/perf/logging-overhead.md</c>.
/// Opt-in, not part of <c>tools/verify.sh</c> (~10 min): <c>DIB4T_PERF=1 dotnet test --project tests/Dib4t.E2E
/// --filter-class '*LoggingOverheadTests'</c>; <c>DIB4T_PERF_ROUND_SECONDS</c> (default 30) sets the length of a round.
/// </summary>
public sealed class LoggingOverheadTests(ITestOutputHelper output)
{
    private const int Users = 20;
    private const int RoundsPerMode = 4;
    private const double P95BudgetMs = 1.0;
    private const double CapacityFloor = 0.90;
    private const int EntriesPerDay = 50_000;
    private const int Days = 30;
    private static readonly long MonthSizeLimitBytes = new LogsOptions().MaxSizeMB * 1024L * 1024 * 3 / 4;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Logging_costs_at_most_1_ms_of_p95_drops_nothing_at_20_users_and_a_month_fits_under_the_size_guard()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("DIB4T_PERF") == "1",
            "set DIB4T_PERF=1 to run the logging overhead check (~10 min, TestResults/perf/)");
        var roundSeconds = Environment.GetEnvironmentVariable("DIB4T_PERF_ROUND_SECONDS") is { Length: > 0 } s
            ? int.Parse(s, CultureInfo.InvariantCulture)
            : 30;

        await using var mongo = new MongoDbBuilder(HarnessOptions.NewMongoImage).Build();
        await mongo.StartAsync(Cancellation);
        var options = HarnessOptions.FromEnvironment();
        await using var on = new Instance("on", mongo, logging: true);
        await using var off = new Instance("off", mongo, logging: false);
        foreach (var instance in new[] { on, off })
        {
            await instance.StartAsync(options.SeedBackup);
        }

        Log($"Dropped after start and restore: {on.Sink.DroppedTotal}");

        var targets = await Targets.LoadAsync(on.Database);
        Log($"Seed: {Path.GetFileName(options.SeedBackup)}; {targets.JobIds.Count} jobs, {targets.Budgets.Count} budgets. "
            + $"{Users} users, rounds of {roundSeconds} s, {RoundsPerMode} per mode and profile.");

        // Warm-up: JIT, Mongo connection pools, the user cache, SQLite file growth.
        foreach (var instance in new[] { on, off })
        {
            await RunRoundAsync([instance], targets, TimeSpan.FromSeconds(Math.Min(roundSeconds, 15)), Profile.Office, seed: 999);
            await RunRoundAsync([instance], targets, TimeSpan.FromSeconds(5), Profile.Saturation, seed: 998);
        }

        Log($"Dropped after warm-up: {on.Sink.DroppedTotal}");

        await on.Sink.FlushAsync(Cancellation);
        var rowsBefore = await on.LogRowCountAsync();
        var requestsOn = 0L;

        var results = new Dictionary<(Profile, bool), List<RoundResult>>();
        var dropped = new Dictionary<Profile, long>();
        foreach (var profile in new[] { Profile.Office, Profile.Saturation })
        {
            var droppedBefore = on.Sink.DroppedTotal;
            var duration = TimeSpan.FromSeconds(profile == Profile.Office ? roundSeconds : Math.Max(5, roundSeconds / 2));
            for (var round = 0; round < RoundsPerMode * 2; round++)
            {
                // Office: both apps in every round, each user alternating between them page by page (paired: the same
                // seconds, the same state of the machine). Saturation: one app per round, ABBA ABBA (on, off, off, on, ...).
                Instance[] instances = profile == Profile.Office ? [on, off] : [(round % 4) is 0 or 3 ? on : off];
                var roundResults = await RunRoundAsync(instances, targets, duration, profile, seed: round / 2);
                for (var i = 0; i < instances.Length; i++)
                {
                    var result = roundResults[i];
                    var logging = instances[i] == on;
                    AddResult(results, (profile, logging), result);
                    if (logging)
                    {
                        requestsOn += result.Latencies.Count;
                    }

                    Log($"{profile,-10} round {round + 1}: logging {(logging ? "on " : "off")} {result.Latencies.Count,7} requests, "
                        + $"{result.Throughput,7:0.0}/s, p50 {Percentile(result.Latencies, 0.50),6:0.00} ms, "
                        + $"p95 {Percentile(result.Latencies, 0.95),6:0.00} ms, errors {result.Errors}, dropped so far {on.Sink.DroppedTotal}");
                }
            }

            dropped[profile] = on.Sink.DroppedTotal - droppedBefore;
        }

        await on.Sink.FlushAsync(Cancellation);
        var rowsWritten = await on.LogRowCountAsync() - rowsBefore;
        var offRows = await off.LogRowCountAsync(httpOnly: true);

        var report = new StringBuilder();
        report.AppendLine("# Logging overhead check (PLAN.md §3.3, §10 Phase 6, C11)").AppendLine()
            .AppendLine(Invariant($"Run {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz} on {Environment.MachineName} ({Environment.ProcessorCount} logical CPUs, {RuntimeInformationText()}), "))
            .AppendLine(Invariant($"seed `{Path.GetFileName(options.SeedBackup)}`, {Users} simulated users, office: {RoundsPerMode * 2} paired rounds (both apps, pages in turn); saturation: {RoundsPerMode} rounds per app, ABBA."))
            .AppendLine()
            .AppendLine("| Profile | Logging | Requests | Throughput (req/s) | p50 (ms) | p95 (ms) | p99 (ms) | Errors |")
            .AppendLine("|---|---|---:|---:|---:|---:|---:|---:|");
        var summary = new Dictionary<(Profile, bool), (double P95, double Throughput)>();
        foreach (var ((profile, logging), rounds) in results.OrderBy(r => r.Key.Item1).ThenByDescending(r => r.Key.Item2))
        {
            var all = rounds.SelectMany(r => r.Latencies).ToList();
            var throughput = rounds.Sum(r => r.Latencies.Count) / rounds.Sum(r => r.Elapsed.TotalSeconds);
            var p95 = Percentile(all, 0.95);
            summary[(profile, logging)] = (p95, throughput);
            report.AppendLine(Invariant($"| {profile} | {(logging ? "on" : "off")} | {all.Count} | {throughput:0.0} | {Percentile(all, 0.50):0.00} | {p95:0.00} | {Percentile(all, 0.99):0.00} | {rounds.Sum(r => r.Errors)} |"));
        }

        var p95Added = summary[(Profile.Office, true)].P95 - summary[(Profile.Office, false)].P95;
        var (ciLow, ciHigh) = BootstrapP95Difference(results[(Profile.Office, true)].SelectMany(r => r.Latencies).ToArray(), results[(Profile.Office, false)].SelectMany(r => r.Latencies).ToArray());
        var capacityRatio = summary[(Profile.Saturation, true)].Throughput / summary[(Profile.Saturation, false)].Throughput;
        var entriesPerRequest = (double)rowsWritten / requestsOn;
        report.AppendLine()
            .AppendLine(Invariant($"- **p95 added by logging (office)**: {p95Added:+0.00;-0.00} ms, 95 % interval {ciLow:+0.00;-0.00} to {ciHigh:+0.00;-0.00} ms (bootstrap; budget ≤ {P95BudgetMs} ms)."))
            .AppendLine(Invariant($"- **Peak throughput with logging (saturation)**: {capacityRatio:P1} of the one without (floor {CapacityFloor:P0})."))
            .AppendLine(Invariant($"- **Dropped log entries**: office {dropped[Profile.Office]}, saturation {dropped[Profile.Saturation]}, start, restore and warm-up {on.Sink.DroppedTotal - dropped.Values.Sum()} (queue {new LogsOptions().QueueLimit:N0}: {new LogsOptions().QueueLimit / ((summary[(Profile.Office, true)].Throughput + summary[(Profile.Office, false)].Throughput) * entriesPerRequest):0} s of a stalled disk at the office load, {new LogsOptions().QueueLimit / (summary[(Profile.Saturation, true)].Throughput * entriesPerRequest):0.0} s at saturation)."))
            .AppendLine(Invariant($"- Entries written during the measured rounds: {rowsWritten:N0} for {requestsOn:N0} requests ({entriesPerRequest:0.00} per request: the HTTP line and the request's Mongo commands). Logging off wrote {offRows} HTTP entries."));

        var month = await SimulateMonthAsync(on);
        report.AppendLine()
            .AppendLine("## Simulated month").AppendLine()
            .AppendLine(Invariant($"The {month.TemplateRows:N0} entries of the load run replayed into a copy of the log store, {EntriesPerDay:N0} a day for {Days} days ({month.Rows:N0} rows, request ids made unique per day), written in daily transactions with the store's own schema, indexes and FTS5 triggers."))
            .AppendLine()
            .AppendLine(Invariant($"- **File size**: {month.Bytes / 1024.0 / 1024.0:0} MB ({(double)month.Bytes / month.Rows:0} bytes per entry incl. indexes and FTS); limit {MonthSizeLimitBytes / 1024 / 1024} MB (75 % of the size guard), size guard {new LogsOptions().MaxSizeMB} MB."))
            .AppendLine(Invariant($"- At {entriesPerRequest:0.00} entries per API request, {EntriesPerDay:N0} entries a day are about {EntriesPerDay / entriesPerRequest:N0} API requests a day."))
            .AppendLine(Invariant($"- Writing the month took {month.WriteTime.TotalSeconds:0} s ({month.Rows / month.WriteTime.TotalSeconds:N0} entries/s: the store's bulk insert rate on this disk, against {(summary[(Profile.Office, true)].Throughput + summary[(Profile.Office, false)].Throughput) * entriesPerRequest:N0}/s at the office load and {summary[(Profile.Saturation, true)].Throughput * entriesPerRequest:N0}/s at saturation); the daily cleanup's delete of one day ({EntriesPerDay:N0} rows, chunks of 5,000) took {month.DeleteDayTime.TotalMilliseconds:0} ms."));

        var reportPath = Path.Combine(options.RepoRoot, "TestResults", "perf", "logging-overhead.md");
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        await File.WriteAllTextAsync(reportPath, report.ToString(), Cancellation);
        Log(report.ToString());
        Log("Report: " + reportPath);

        results.Values.SelectMany(r => r).Sum(r => r.Errors).Should().Be(0, "every request of the load run succeeds");
        offRows.Should().Be(0, "logging off writes no request entries");
        dropped[Profile.Office].Should().Be(0, "the queue never drops at the load of 20 users");
        (on.Sink.DroppedTotal - dropped.Values.Sum()).Should().Be(0, "nothing is dropped at start, restore and warm-up");
        p95Added.Should().BeLessThanOrEqualTo(P95BudgetMs, "logging may add at most 1 ms to the p95 request time");
        capacityRatio.Should().BeGreaterThanOrEqualTo(CapacityFloor, "logging makes no measurable change in throughput");
        month.Bytes.Should().BeLessThan(MonthSizeLimitBytes, "a month of logs at the top of the §3.3 estimate stays well under the size guard");
    }

    private static void AddResult(Dictionary<(Profile, bool), List<RoundResult>> results, (Profile, bool) key, RoundResult result)
    {
        if (!results.TryGetValue(key, out var list))
        {
            results[key] = list = [];
        }

        list.Add(result);
    }

    private static string RuntimeInformationText() =>
        System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription + ", "
        + System.Runtime.InteropServices.RuntimeInformation.OSDescription;

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    private void Log(string text) => output.WriteLine(text);

    internal static double Percentile(IReadOnlyCollection<double> values, double percentile)
    {
        if (values.Count == 0)
        {
            return double.NaN;
        }

        var sorted = values.Order().ToArray();
        var rank = (int)Math.Ceiling(percentile * sorted.Length) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
    }

    /// <summary>95 % bootstrap interval (1,000 resamples) of p95(<paramref name="on"/>) − p95(<paramref name="off"/>).</summary>
    private static (double Low, double High) BootstrapP95Difference(double[] on, double[] off)
    {
        var random = new Random(20261203);
        var differences = new double[1000];
        var sampleOn = new double[on.Length];
        var sampleOff = new double[off.Length];
        for (var i = 0; i < differences.Length; i++)
        {
            for (var j = 0; j < sampleOn.Length; j++)
            {
                sampleOn[j] = on[random.Next(on.Length)];
            }

            for (var j = 0; j < sampleOff.Length; j++)
            {
                sampleOff[j] = off[random.Next(off.Length)];
            }

            differences[i] = Percentile(sampleOn, 0.95) - Percentile(sampleOff, 0.95);
        }

        return (Percentile(differences, 0.025), Percentile(differences, 0.975));
    }

    /// <summary>
    /// <see cref="Users"/> users, each on its own connection, for <paramref name="duration"/>. A user opens a page
    /// (its API calls one after the other, as the page asks them), then thinks (office) or goes on at once (saturation).
    /// Every request's time from send to the end of its body is recorded. With several apps, each user's pages go to
    /// them in turn (user <c>u</c>'s page <c>p</c> to app <c>(u + p) mod n</c>): one result per app, same time window.
    /// </summary>
    private static async Task<RoundResult[]> RunRoundAsync(Instance[] instances, Targets targets, TimeSpan duration, Profile profile, int seed)
    {
        var latencies = new List<double>[instances.Length, Users];
        var errors = new int[instances.Length];
        var stopwatch = Stopwatch.StartNew();
        var end = stopwatch.Elapsed + duration;
        var users = Enumerable.Range(0, Users).Select(async user =>
        {
            var random = new Random(HashCode.Combine(seed, user, profile));
            var clients = instances.Select(instance => instance.CreateUserClient()).ToArray();
            try
            {
                for (var i = 0; i < instances.Length; i++)
                {
                    latencies[i, user] = new List<double>(4096);
                }

                if (profile == Profile.Office)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(random.Next(0, 2000)), Cancellation); // users do not start in step
                }

                for (var page = user; stopwatch.Elapsed < end; page++)
                {
                    var target = page % instances.Length;
                    foreach (var request in targets.NextPage(random))
                    {
                        var started = Stopwatch.GetTimestamp();
                        using var message = request.ToMessage();
                        using var response = await clients[target].SendAsync(message, HttpCompletionOption.ResponseContentRead, Cancellation);
                        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        if (!response.IsSuccessStatusCode)
                        {
                            Interlocked.Increment(ref errors[target]);
                        }

                        latencies[target, user].Add(elapsed);
                    }

                    if (profile == Profile.Office)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(random.Next(500, 2000)), Cancellation);
                    }
                }
            }
            finally
            {
                foreach (var client in clients)
                {
                    client.Dispose();
                }
            }
        });
        await Task.WhenAll(users);
        return Enumerable.Range(0, instances.Length)
            .Select(i => new RoundResult(
                Enumerable.Range(0, Users).SelectMany(user => latencies[i, user]).ToList(), errors[i], stopwatch.Elapsed))
            .ToArray();
    }

    /// <summary>
    /// Replays the load run's entries into a copy of the store (<c>VACUUM INTO</c>: the app's own schema, indexes and
    /// FTS triggers), <see cref="EntriesPerDay"/> a day for <see cref="Days"/> days, then measures the file; finally
    /// deletes the oldest day in chunks as the daily cleanup does.
    /// </summary>
    private static async Task<MonthResult> SimulateMonthAsync(Instance instance)
    {
        var copy = Path.Combine(Path.GetTempPath(), $"dib4t-perf-month-{Guid.NewGuid():N}.db");
        try
        {
            await using (var source = new SqliteConnection($"Data Source={instance.LogStorePath};Mode=ReadOnly;Pooling=False"))
            {
                await source.OpenAsync(Cancellation);
                await ExecuteAsync(source, $"VACUUM INTO '{copy.Replace("'", "''", StringComparison.Ordinal)}'");
            }

            await using var db = new SqliteConnection($"Data Source={copy};Pooling=False");
            await db.OpenAsync(Cancellation);
            await ExecuteAsync(db, "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
            await ExecuteAsync(db, """
                CREATE TEMP TABLE template AS
                    SELECT row_number() OVER (ORDER BY id) - 1 AS n, timestamp_utc, level, category, source_context, message,
                           exception, properties_json, request_id, user_name
                    FROM logs WHERE level <> 'Debug';
                DELETE FROM logs;
                INSERT INTO logs_fts (logs_fts) VALUES ('rebuild');
                """);
            var templateRows = await ScalarAsync(db, "SELECT count(*) FROM template");
            await ExecuteAsync(db, "VACUUM");

            var start = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
            var write = Stopwatch.StartNew();
            for (var day = 0; day < Days; day++)
            {
                await using var transaction = (SqliteTransaction)await db.BeginTransactionAsync(Cancellation);
                await ExecuteAsync(db, Invariant($"""
                    WITH RECURSIVE seq(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM seq WHERE i < {EntriesPerDay - 1})
                    INSERT INTO logs (timestamp_utc, level, category, source_context, message, exception, properties_json, request_id, user_name)
                    SELECT {start} + {day} * 86400000 + seq.i * 86400000 / {EntriesPerDay}, t.level, t.category, t.source_context,
                           t.message, t.exception, t.properties_json,
                           CASE WHEN t.request_id IS NULL THEN NULL ELSE substr(t.request_id, 1, length(t.request_id) - 2) || printf('%02x', {day}) END,
                           t.user_name
                    FROM seq JOIN template t ON t.n = seq.i % {templateRows}
                    """), transaction);
                await transaction.CommitAsync(Cancellation);
            }

            write.Stop();
            await ExecuteAsync(db, "PRAGMA wal_checkpoint(TRUNCATE)");
            var rows = await ScalarAsync(db, "SELECT count(*) FROM logs");
            var bytes = await ScalarAsync(db, "SELECT page_count * page_size FROM pragma_page_count(), pragma_page_size()");

            var delete = Stopwatch.StartNew();
            var dayEnd = start + 86400000;
            while (true)
            {
                await using var transaction = (SqliteTransaction)await db.BeginTransactionAsync(Cancellation);
                var deleted = await ExecuteAsync(db, Invariant($"DELETE FROM logs WHERE id IN (SELECT id FROM logs WHERE timestamp_utc < {dayEnd} ORDER BY timestamp_utc LIMIT 5000)"), transaction);
                await transaction.CommitAsync(Cancellation);
                if (deleted == 0)
                {
                    break;
                }
            }

            delete.Stop();
            return new MonthResult(templateRows, rows, bytes, write.Elapsed, delete.Elapsed);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { copy, copy + "-wal", copy + "-shm" })
            {
                DeleteTempFile(file);
            }
        }
    }

    private static void DeleteTempFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // still held by a host that is shutting down (Windows); it is a temp file
        }
    }

    private static async Task<int> ExecuteAsync(SqliteConnection db, string sql, SqliteTransaction? transaction = null)
    {
        await using var command = db.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        command.CommandTimeout = 0;
        return await command.ExecuteNonQueryAsync(Cancellation);
    }

    private static async Task<long> ScalarAsync(SqliteConnection db, string sql)
    {
        await using var command = db.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(Cancellation), CultureInfo.InvariantCulture);
    }

    private enum Profile
    {
        Office,
        Saturation,
    }

    private sealed record RoundResult(List<double> Latencies, int Errors, TimeSpan Elapsed)
    {
        public double Throughput => Latencies.Count / Elapsed.TotalSeconds;
    }

    private sealed record MonthResult(long TemplateRows, long Rows, long Bytes, TimeSpan WriteTime, TimeSpan DeleteDayTime);

    private sealed record ApiRequest(HttpMethod Method, string Path, string? JsonBody = null)
    {
        public HttpRequestMessage ToMessage() => new(Method, new Uri(Path, UriKind.Relative))
        {
            Content = JsonBody is null ? null : new StringContent(JsonBody, Encoding.UTF8, "application/json"),
        };
    }

    /// <summary>Ids of the seed's jobs and budgets, and the page mix (what each client page asks when it opens).</summary>
    private sealed record Targets(IReadOnlyList<string> JobIds, IReadOnlyList<(string Id, string Number)> Budgets)
    {
        private static readonly HttpMethod Get = HttpMethod.Get;

        public static async Task<Targets> LoadAsync(IMongoDatabase database)
        {
            var jobs = await database.GetCollection<BsonDocument>("jobs").Find(FilterDefinition<BsonDocument>.Empty)
                .Project(Builders<BsonDocument>.Projection.Include("_id")).ToListAsync(Cancellation);
            var budgets = await database.GetCollection<BsonDocument>("budgets")
                .Find(Builders<BsonDocument>.Filter.Type("budgetNumber", BsonType.String))
                .Project(Builders<BsonDocument>.Projection.Include("budgetNumber")).ToListAsync(Cancellation);
            return new Targets(
                jobs.Select(j => j["_id"].ToString()!).ToList(),
                budgets.Select(b => (b["_id"].ToString()!, b["budgetNumber"].AsString)).ToList());
        }

        public IEnumerable<ApiRequest> NextPage(Random random)
        {
            var job = JobIds[random.Next(JobIds.Count)];
            var (budget, number) = Budgets[random.Next(Budgets.Count)];
            var pick = random.Next(100);
            return pick switch
            {
                // Jobs board (the users' first tab): the unfinished jobs and the tab counters.
                < 30 => [new(Get, "api/job/getUnfinished"), new(Get, "api/job/getCounts")],
                // Job details.
                < 45 => [new(Get, "api/job/getById/" + job)],
                // Budget details: the budget, its tasks, the task types, the prices.
                < 60 => [new(Get, "api/budget/getbyid/" + budget), new(Get, "api/task/getBudgetTasks/" + budget),
                    new(Get, "api/task/gettasktypes"), new(Get, "api/prices")],
                // Budgets list.
                < 70 => [new(Get, "api/budget/")],
                // Readings: a scanned budget number.
                < 82 => [new(Get, "api/job/getByBudgetNumber/" + Uri.EscapeDataString(number))],
                // Dashboard.
                < 85 => [new(Get, "api/job/getValidTryOnFirstTestCountersByYear/" + DateTime.Now.Year.ToString(CultureInfo.InvariantCulture))],
                // Entities.
                < 88 => [new(Get, "api/entity/getall")],
                // A change on the board: priority, then the job again.
                _ => [new(HttpMethod.Patch, "api/job/changeJobPriority/" + job,
                        $$"""{"priority":"{{JobPriorities.All[random.Next(JobPriorities.All.Count)]}}"}"""),
                    new(Get, "api/job/getById/" + job)],
            };
        }
    }

    /// <summary>The new app on a real Kestrel port with its own database and log store; logging on or off.</summary>
    private sealed class Instance(string name, MongoDbContainer mongo, bool logging) : IAsyncDisposable
    {
        private static readonly TestUser User = TestUser.Admin with { Name = "Perf user", Email = "perf.user@dib4t.local" };

        private WebApplicationFactory<Program>? _factory;
        private string _token = null!;

        public string LogStorePath { get; } = Path.Combine(Path.GetTempPath(), $"dib4t-perf-logs-{Guid.NewGuid():N}.db");

        private string BackupDirectory { get; } = Path.Combine(Path.GetTempPath(), $"dib4t-perf-backups-{Guid.NewGuid():N}");

        public Uri BaseUrl { get; private set; } = null!;

        public IMongoDatabase Database { get; private set; } = null!;

        public LogStoreSink Sink => _factory!.Services.GetRequiredService<LogStoreSink>();

        public async Task StartAsync(string seedBackup)
        {
            var connectionString = new MongoUrlBuilder(mongo.GetConnectionString())
            {
                DatabaseName = "dib4t_" + name,
                AuthenticationSource = "admin",
                RetryWrites = false,
            }.ToString();
            Database = new MongoClient(connectionString).GetDatabase("dib4t_" + name);
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder
                    .UseEnvironment("Development")
                    .UseSetting("Mongo:ConnectionString", connectionString)
                    .UseSetting("Logs:Path", LogStorePath)
                    .UseSetting("Backup:Directory", BackupDirectory)
                    // As in production (appsettings.json): console Warning and up.
                    .UseSetting("Logs:ConsoleMinimumLevel", "Warning");
                if (!logging)
                {
                    foreach (var key in new[] { "Default", "Override:Microsoft", "Override:Microsoft.Hosting.Lifetime", "Override:System" })
                    {
                        builder.UseSetting("Serilog:MinimumLevel:" + key, "Fatal");
                    }
                }
            });
            _factory.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
            _factory.StartServer();
            BaseUrl = new Uri(_factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First() + "/");
            _token = User.TokenFrom(_factory.Services);

            // The seed through the app's own restore (as a user uploads it); then the perf user again (the restore replaced users).
            await User.SaveAsync(Database, Cancellation);
            using (var http = CreateUserClient())
            {
                http.Timeout = TimeSpan.FromMinutes(5);
                using var content = new ByteArrayContent(await File.ReadAllBytesAsync(seedBackup, Cancellation));
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using var response = await http.PostAsync(new Uri("api/database/restore", UriKind.Relative), content, Cancellation);
                response.EnsureSuccessStatusCode();
            }

            await User.SaveAsync(Database, Cancellation);
        }

        /// <summary>One user: its own connection (as one browser), signed with the perf user's token.</summary>
        public HttpClient CreateUserClient()
        {
            var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 6 }) { BaseAddress = BaseUrl };
            http.DefaultRequestHeaders.Add(AuthTexts.TokenHeader, _token);
            return http;
        }

        public async Task<long> LogRowCountAsync(bool httpOnly = false)
        {
            await using var db = new SqliteConnection($"Data Source={LogStorePath};Mode=ReadOnly;Pooling=False");
            await db.OpenAsync(Cancellation);
            return await ScalarAsync(db, httpOnly ? "SELECT count(*) FROM logs WHERE category = 'Http'" : "SELECT count(*) FROM logs");
        }

        public async ValueTask DisposeAsync()
        {
            if (_factory is not null)
            {
                await _factory.DisposeAsync();
            }

            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { LogStorePath, LogStorePath + "-wal", LogStorePath + "-shm" })
            {
                DeleteTempFile(file);
            }

            if (Directory.Exists(BackupDirectory))
            {
                Directory.Delete(BackupDirectory, recursive: true);
            }
        }
    }
}
