using Dib4t.E2E.Harness;
using Dib4t.E2E.Pages.Blazor;
using MongoDB.Bson;

namespace Dib4t.E2E;

/// <summary>
/// Jobs (PLAN.md §7.3, §10 Phase 4): "Criar obra" on a budget, a state change and a priority on the board, and the
/// label print. The app does not run in Production here, so no NAS or printer is involved (those are the golden
/// replays in <c>Dib4t.Server.Tests</c>).
/// </summary>
public sealed class JobsTests(E2EHarness harness) : E2ETest(harness)
{
    /// <summary>
    /// Job create (§10 Phase 4 step 1): "Criar obra" marks the budget with <c>hasGenerateJob</c> and saves one job with
    /// the typed values; every other document stays the seed's.
    /// </summary>
    [Fact]
    public async Task Criar_obra_marks_the_budget_and_saves_the_job()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        // The latest revision of a number without a job, complete with its PDF (the menu offers "Criar obra"), with tasks.
        var withTasks = seeded.Collections["tasks"].Select(t => t["budgetId"].AsObjectId).ToHashSet();
        var budget = seeded.Collections["budgets"].GroupBy(b => b["budgetNumber"].AsString)
            .Where(g => !g.Any(b => b.GetValue("hasGenerateJob", false).AsBoolean))
            .Select(g => g.OrderByDescending(b => b.GetValue("revision", 0).ToDouble()).First())
            .Where(b => b.GetValue("complete", false).AsBoolean && b.GetValue("wasPdfDownloaded", false).AsBoolean && withTasks.Contains(b["_id"].AsObjectId))
            .OrderByDescending(b => b["budgetNumber"].AsString, StringComparer.Ordinal).First();
        var (id, number, revision) = (budget["_id"].AsObjectId, budget["budgetNumber"].AsString, budget.GetValue("revision", 0).ToDouble());
        var job = new JobValues("2030-01-15", "Em Aprovação", "ENC E2E 7", IsOfficial: true);
        try
        {
            var session = await SignInAsync();
            var budgets = new NewBudgetsPage(session.Page);
            await budgets.GotoAsync();
            await budgets.CreateJobAsync(number, revision, job);
            var saved = await Harness.New.SnapshotAsync(Cancellation);

            var known = seeded.Collections["jobs"].Select(j => j["_id"]).ToHashSet();
            var created = saved.Collections["jobs"].Where(j => !known.Contains(j["_id"])).Should().ContainSingle().Subject;
            (created["budget"].AsObjectId, created["state"].AsString, created["orderIdentification"].AsString).Should().Be((id, "Em Aprovação", "ENC E2E 7"));
            created["dueDate"].ToUniversalTime().Should().Be(new DateTime(2030, 1, 15, 0, 0, 0, DateTimeKind.Utc));
            created["startDate"].ToUniversalTime().Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(2));
            saved.Collections["budgets"].Single(b => b["_id"] == id)["hasGenerateJob"].AsBoolean.Should().BeTrue();
            bool Touched(string c, BsonDocument d) => (c == "jobs" && !known.Contains(d["_id"])) || (c == "budgets" && d["_id"] == id);
            Except(saved, Touched).DiffFrom(Except(seeded, Touched)).Should().BeEmpty("every other document stays the seed's");
        }
        finally
        {
            await Harness.LoadSeedAsync(Cancellation); // back to the seed for the other tests
        }
    }

    /// <summary>
    /// Jobs board (§10 Phase 4 step 2): on a seeded development job, "Em Aprovação" through the statistics dialog with the
    /// hours typed, then "Não prioritária" in the approval tab, save the job's state, priority and hours; nothing else
    /// changes.
    /// </summary>
    [Fact]
    public async Task A_state_change_and_a_priority_save_the_job()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        var target = BoardJob(seeded);
        var number = seeded.Collections["budgets"].Single(b => b["_id"] == target["budget"])["budgetNumber"].AsString;
        try
        {
            var session = await SignInAsync();
            var jobs = new NewJobsPage(session.Page);
            await jobs.GotoAsync("Desenvolvimento");
            await jobs.ChangeStateAsync(number, "Em Aprovação", "1");
            await jobs.GotoAsync("Em aprovação");
            await jobs.ChangePriorityAsync(number, "Não prioritária");
            var saved = await Harness.New.SnapshotAsync(Cancellation);

            var job = saved.Collections["jobs"].Single(j => j["_id"] == target["_id"]);
            (job["state"].AsString, job["priority"].AsString, job["devStatistic"]["numberOfHoursUsed"].ToDouble()).Should().Be(("Em Aprovação", "Baixa", 1));
            bool Touched(string c, BsonDocument d) => c == "jobs" && d["_id"] == target["_id"];
            Except(saved, Touched).DiffFrom(Except(seeded, Touched)).Should().BeEmpty("nothing else is written");
        }
        finally
        {
            await Harness.LoadSeedAsync(Cancellation);
        }
    }

    /// <summary>
    /// Label print (PLAN.md §5, §10 Phase 4 step 4): "Imprimir" in the options menu of a seeded job, "Produção" unticked,
    /// sends <c>{"maquinacao":true,"producao":false}</c> to <c>POST /api/job/print/:budgetId</c>. The app does not run in
    /// Production, so it answers 400 "Só funciona em produção!", shows it as the error toast, closes the dialog and
    /// changes nothing (the printing itself is the golden replay in <c>Dib4t.Server.Tests</c>).
    /// </summary>
    [Fact]
    public async Task Imprimir_sends_the_request_and_shows_the_answer()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        var target = BoardJob(seeded);
        var number = seeded.Collections["budgets"].Single(b => b["_id"] == target["budget"])["budgetNumber"].AsString;
        var session = await SignInAsync();
        var jobs = new NewJobsPage(session.Page);
        await jobs.GotoAsync("Desenvolvimento");

        var outcome = await jobs.PrintLabelsAsync(number, production: false, machining: true);

        outcome.Should().Be(new PrintOutcome("""{"maquinacao":true,"producao":false}""", 400, "Só funciona em produção!", "Só funciona em produção!"));
        (await Harness.New.SnapshotAsync(Cancellation)).DiffFrom(seeded).Should().BeEmpty("nothing is written");
    }

    /// <summary>
    /// A seeded development job on the first page of both tabs it is used in, whose budgeted development hours are its
    /// budget's (so the deviation the dialog computes is the one the server checks).
    /// </summary>
    private static BsonDocument BoardJob(DbSnapshot seed)
    {
        var budgets = seed.Collections["budgets"].ToDictionary(b => b["_id"]);
        var tasks = seed.Collections["tasks"].Where(t => t.GetValue("taskType", "").AsString == "development")
            .GroupBy(t => t["budgetId"]).ToDictionary(g => g.Key, g => g.Aggregate(0.0, (sum, t) => sum + t["quantity"].ToDouble()));
        static int Bucket(BsonDocument j) => j.GetValue("priority", BsonNull.Value).ToString() switch { "Alta" => 0, "Média" => 1, _ => 2 };
        List<BsonDocument> Board(string state) =>
            [.. seed.Collections["jobs"].Where(j => j.GetValue("state", "").AsString == state).OrderBy(Bucket).ThenBy(j => j["dueDate"].ToUniversalTime())];
        var development = Board("Desenvolvimento");
        var approval = Board("Em Aprovação");
        return development.Take(25).First(j =>
            j.Contains("devStatistic") && budgets.ContainsKey(j["budget"]) && j.GetValue("priority", "").ToString() != "Baixa"
            && tasks.TryGetValue(j["budget"], out var sum) && sum > 1 && sum == j["devStatistic"]["budgetedHours"].ToDouble()
            && approval.Count(a => Bucket(a) < 2 || a["dueDate"].ToUniversalTime() <= j["dueDate"].ToUniversalTime()) < 25);
    }
}
