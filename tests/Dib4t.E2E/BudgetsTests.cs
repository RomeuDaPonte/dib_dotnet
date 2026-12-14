using Dib4t.E2E.Harness;
using Dib4t.E2E.Pages.Blazor;
using MongoDB.Bson;

namespace Dib4t.E2E;

/// <summary>
/// Budget list (PLAN.md §7.1, §10 Phase 3 step 1): a budget created, cloned and an existing one given a new revision
/// show the success message and the new row, and save the three new budgets (with the revision's copied tasks);
/// every other document stays the seed's.
/// </summary>
public sealed class BudgetsTests(E2EHarness harness) : E2ETest(harness)
{
    [Fact]
    public async Task Create_clone_and_new_revision_save_the_new_budgets()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        var seedIds = seeded.Collections["budgets"].Select(b => b["_id"].AsObjectId).ToHashSet();
        // A client whose name the dialogs can be searched by (no outer or double spaces).
        static bool Plain(BsonValue value) => value.IsString && value.AsString == value.AsString.Trim() && !value.AsString.Contains("  ", StringComparison.Ordinal);
        var client = seeded.Collections["entities"].Where(e => Plain(e["name"]) && e["type"] != "Fornecedor" && e.Contains("paymentCondition"))
            .OrderBy(e => e["name"].AsString, StringComparer.Ordinal).First();
        // The latest revision of the newest number that is complete and has no job (the menu offers "Nova revisão").
        var latest = seeded.Collections["budgets"].GroupBy(b => b["budgetNumber"].AsString)
            .Select(g => g.OrderByDescending(b => b.GetValue("revision", 0).ToDouble()).First())
            .OrderByDescending(b => b["budgetNumber"].AsString, StringComparer.Ordinal).Take(25).ToList();
        var revised = latest.First(b => b.GetValue("complete", false).AsBoolean && !b.GetValue("hasGenerateJob", false).AsBoolean);
        var revisedNumber = revised["budgetNumber"].AsString;
        var revisedRevision = revised.GetValue("revision", 0).ToDouble();
        var created = new BudgetValues(client["name"].AsString, "Prensa E2E teste", "Eng Teste");
        try
        {
            var session = await SignInAsync();
            var budgets = new NewBudgetsPage(session.Page);
            await budgets.GotoAsync();
            var message = await AfterAsync(budgets, () => budgets.CreateAsync(created));
            var number = NewNumber(await Harness.New.SnapshotAsync(Cancellation), seedIds);
            await budgets.CloneAsync(number, created with { Descriptive = "Copia E2E", PersonInCharge = "Sr Clone" });
            await budgets.CreateRevisionAsync(revisedNumber, revisedRevision);
            await session.Page.ReloadAsync();
            await budgets.GotoAsync();
            var row = await budgets.RowAsync(number);
            var saved = await Harness.New.SnapshotAsync(Cancellation);

            message.Should().Be("Orçamento criado com sucesso!");
            row.Skip(1).Take(3).Should().Equal(client["name"].AsString, "Prensa E2E teste", "Eng Teste");
            var added = saved.Collections["budgets"].Where(b => !seedIds.Contains(b["_id"].AsObjectId)).ToList();
            added.Should().HaveCount(3, "the new budget, its clone and the new revision");
            var original = added.Single(b => b["budgetNumber"] == number);
            (original["client"], original["descriptive"].AsString, original["personInCharge"].AsString, original.GetValue("revision", 0).ToDouble())
                .Should().Be((client["_id"], "Prensa E2E teste", "Eng Teste", 0));
            var clone = added.Single(b => b["descriptive"] == "Copia E2E");
            clone["budgetNumber"].AsString.Should().NotBe(number, "a clone gets the next number");
            (clone["client"], clone["personInCharge"].AsString).Should().Be((client["_id"], "Sr Clone"));
            var revision = added.Single(b => b["budgetNumber"] == revisedNumber);
            revision["revision"].ToDouble().Should().Be(revisedRevision + 1);
            (revision["complete"].AsBoolean, revision.GetValue("hasGenerateJob", false).AsBoolean).Should().Be((false, false));
            saved.Collections["tasks"].Count(t => t["budgetId"] == revision["_id"])
                .Should().Be(seeded.Collections["tasks"].Count(t => t["budgetId"] == revised["_id"]), "the new revision copies the tasks");

            var addedIds = added.Select(b => b["_id"]).ToHashSet();
            Except(saved, (c, d) => (c == "budgets" && addedIds.Contains(d["_id"])) || (c == "tasks" && d.Contains("budgetId") && addedIds.Contains(d["budgetId"])))
                .DiffFrom(seeded).Should().BeEmpty("every other document stays the seed's");
        }
        finally
        {
            await Harness.LoadSeedAsync(Cancellation); // back to the seed for the other tests
        }
    }

    /// <summary>Runs <paramref name="action"/> and returns the next notification's text.</summary>
    private static async Task<string> AfterAsync(NewBudgetsPage page, Func<Task> action)
    {
        var before = await page.Notification.CountAsync();
        await action();
        var next = page.Notification.Nth(before);
        await next.WaitForAsync(new() { Timeout = 15_000 });
        return (await next.InnerTextAsync()).Trim();
    }

    private static string NewNumber(DbSnapshot snapshot, HashSet<ObjectId> seed) =>
        snapshot.Collections["budgets"].Single(b => !seed.Contains(b["_id"].AsObjectId))["budgetNumber"].AsString;
}
