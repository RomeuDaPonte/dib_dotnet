using Dib4t.E2E.Harness;
using Dib4t.E2E.Pages.Blazor;
using MongoDB.Bson;

namespace Dib4t.E2E;

/// <summary>
/// Job details (PLAN.md §7.3, §10 Phase 4 step 3): on a seeded machining job, the machining hours and the components
/// typed and left, an observation written, and "Verificação e controlo de forma" ticked OK update the cost summary
/// and save the job; nothing else changes.
/// </summary>
public sealed class JobDetailsTests(E2EHarness harness) : E2ETest(harness)
{
    [Fact]
    public async Task Registered_values_an_observation_and_a_check_save_the_job()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        var target = DetailsJob(seeded);
        var id = target["_id"].ToString()!;
        try
        {
            var session = await SignInAsync();
            var details = new NewJobDetailsPage(session.Page);
            await details.GotoAsync(id);
            var before = await details.SummaryAsync();
            await details.RegisterAsync("Maquinação", "7");
            await details.RegisterAsync("Componentes", "250.5");
            await details.CommentsAsync("Nota E2E dos detalhes");
            await details.CheckMachiningOkAsync(0);
            var after = await details.SummaryAsync();
            var saved = await Harness.New.SnapshotAsync(Cancellation);

            after.Should().HaveCount(before.Count).And.NotEqual(before, "the cost summary follows the registered values");
            var job = saved.Collections["jobs"].Single(j => j["_id"] == target["_id"]);
            (job["machiningStatistic"]["numberOfHoursUsed"].ToDouble(), job["components"].ToDouble(), job["comments"].AsString,
                job["machiningStatistic"]["verificationAndShapeControl"].AsString).Should().Be((7, 250.5, "Nota E2E dos detalhes", "Ok"));
            bool Touched(string c, BsonDocument d) => c == "jobs" && d["_id"] == target["_id"];
            Except(saved, Touched).DiffFrom(Except(seeded, Touched)).Should().BeEmpty("nothing else is written");
        }
        finally
        {
            await Harness.LoadSeedAsync(Cancellation);
        }
    }

    /// <summary>A seeded machining job with its budget, machining tasks and all three statistics.</summary>
    private static BsonDocument DetailsJob(DbSnapshot seed)
    {
        var budgets = seed.Collections["budgets"].Select(b => b["_id"]).ToHashSet();
        var machining = seed.Collections["tasks"].Where(t => t.GetValue("taskType", "").AsString == "machining").Select(t => t["budgetId"]).ToHashSet();
        return seed.Collections["jobs"].First(j => j.GetValue("state", "").AsString == "Maquinação" && budgets.Contains(j["budget"]) && machining.Contains(j["budget"])
            && j.Contains("devStatistic") && j.Contains("machiningStatistic") && j.Contains("assemblyStatistic")
            && j["machiningStatistic"]["verificationAndShapeControl"].AsString != "Ok" && j["components"].ToDouble() != 250.5);
    }
}
