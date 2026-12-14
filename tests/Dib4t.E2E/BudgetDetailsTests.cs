using Dib4t.E2E.Harness;
using Dib4t.E2E.Pages.Blazor;
using Microsoft.Playwright;
using MongoDB.Bson;
using MongoDB.Bson.IO;

namespace Dib4t.E2E;

/// <summary>
/// Budget details (PLAN.md §7.1, §10 Phase 3 step 2): a quantity and a unit price changed, a task added below the
/// first one, margin, days and validity changed, the description written and "Concluir" update the totals, show
/// "Orçamento completo" and save exactly those changes (the budget's tasks get their place in the list, every other
/// document stays the seed's). Then the import (D24): the edited budget's tasks and description go into the highest
/// revision of another number, nothing is deleted. A locked budget refuses a change with a warning and writes nothing.
/// </summary>
public sealed class BudgetDetailsTests(E2EHarness harness) : E2ETest(harness)
{
    private const string Description = "Texto E2E\nsegunda linha";

    private static readonly JsonWriterSettings Canonical = new() { OutputMode = JsonOutputMode.CanonicalExtendedJson };

    [Fact]
    public async Task Details_edits_update_the_totals_and_save_the_changes()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        var budgets = seeded.Collections["budgets"];
        var tasks = seeded.Collections["tasks"];
        int TaskCount(BsonDocument b) => tasks.Count(t => t["budgetId"] == b["_id"]);
        var revisions = budgets.GroupBy(b => b["budgetNumber"].AsString).ToDictionary(g => g.Key, g => g.Count());
        // An editable budget (latest revision, not complete, no job) with at least two tasks, a total and a description.
        var edited = budgets.GroupBy(b => b["budgetNumber"].AsString)
            .Select(g => g.OrderByDescending(b => b.GetValue("revision", 0).ToDouble()).First())
            .Where(b => !b.GetValue("complete", false).AsBoolean && !b.GetValue("hasGenerateJob", false).AsBoolean
                        && b.Contains("total") && b.Contains("description") && TaskCount(b) >= 2)
            .OrderByDescending(b => b["budgetNumber"].AsString, StringComparer.Ordinal).First();
        // D24 import target: the highest revision of another number, without a job.
        var target = budgets.GroupBy(b => b["budgetNumber"].AsString)
            .Select(g => g.OrderByDescending(b => b.GetValue("revision", 0).ToDouble()).First())
            .Where(b => b["budgetNumber"] != edited["budgetNumber"] && !b.GetValue("hasGenerateJob", false).AsBoolean && revisions[b["budgetNumber"].AsString] > 1)
            .OrderByDescending(b => b["budgetNumber"].AsString, StringComparer.Ordinal).First();
        var id = edited["_id"].ToString()!;
        try
        {
            var page = await OpenDetailsAsync();
            await page.GotoAsync(id);
            var before = await page.TotalsAsync();

            await WritesAsync(page.Page, 2, async () => { await page.Quantity(0).FillAsync("3"); await page.Quantity(0).PressAsync("Tab"); });
            await WritesAsync(page.Page, 2, async () => { await page.UnitPrice(1).FillAsync("12.5"); await page.UnitPrice(1).PressAsync("Tab"); });
            var count = await page.Tasks.CountAsync();
            await WritesAsync(page.Page, 2, () => page.AddTaskAsync(0));
            (await page.Tasks.CountAsync()).Should().Be(count + 1);
            await WritesAsync(page.Page, 2, async () => { await page.Margin.FillAsync("28"); await page.Margin.PressAsync("Tab"); });
            // The margin's Tab left the focus on the total, which saves on blur and then shows the saved values again:
            // that save ends before the days are typed, or it would put back the saved days.
            await WritesAsync(page.Page, 1, () => page.Days.FocusAsync());
            await WritesAsync(page.Page, 1, async () => { await page.Days.FillAsync("45"); await page.Days.PressAsync("Tab"); });
            await WritesAsync(page.Page, 1, async () => { await page.Validity.FillAsync("15"); await page.Validity.PressAsync("Tab"); });
            var after = await page.TotalsAsync();

            await page.ToggleViewAsync();
            await WritesAsync(page.Page, 1, async () => { await page.Description.FillAsync(Description); await page.Description.PressAsync("Tab"); });
            var message = await NextNotificationAsync(page, () => WritesAsync(page.Page, 1, page.CompleteAsync));
            await page.ToggleViewAsync();
            var saved = await Harness.New.SnapshotAsync(Cancellation);

            message.Should().Be("Orçamento completo");
            after.Should().HaveCount(before.Count).And.NotEqual(before, "the totals follow the changes");
            after[0].Should().StartWith("Tarefas - ");
            var budget = saved.Collections["budgets"].Single(b => b["_id"].ToString() == id);
            (budget["margin"].ToDouble(), budget["daysNeededToDoTheWork"].ToDouble(), budget["validity"].ToDouble()).Should().Be((28, 45, 15));
            (budget["description"].AsString, budget["complete"].AsBoolean).Should().Be((Description, true));
            var own = TasksOf(saved, id);
            own.Should().HaveCount(TaskCount(edited) + 1, "one task added");
            own.Should().Contain(t => t["quantity"].ToDouble() == 3).And.Contain(t => t["unitPrice"].ToDouble() == 12.5);
            own.Should().OnlyContain(t => t.Contains("position"), "adding below a task places every task of the budget");
            own.Select(t => t["position"].ToDouble()).Should().BeEquivalentTo(Enumerable.Range(0, own.Count).Select(i => (double)i));
            own.Where(t => !tasks.Any(s => s["_id"] == t["_id"])).Should().ContainSingle()
                .Which["position"].ToDouble().Should().Be(1, "the new task is right below the first one");
            Others(saved, id).DiffFrom(Others(seeded, id)).Should().BeEmpty("nothing else is written");

            await ImportIntoAsync(page, id, target);
        }
        finally
        {
            await Harness.LoadSeedAsync(Cancellation);
        }
    }

    [Fact]
    public async Task A_locked_budget_refuses_a_change_with_a_warning()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        var locked = seeded.Collections["budgets"].GroupBy(b => b["budgetNumber"].AsString)
            .Select(g => g.OrderByDescending(b => b.GetValue("revision", 0).ToDouble()).First())
            .Where(b => b.GetValue("complete", false).AsBoolean && b.GetValue("wasPdfDownloaded", false).AsBoolean && !b.GetValue("hasGenerateJob", false).AsBoolean
                        && seeded.Collections["tasks"].Any(t => t["budgetId"] == b["_id"]))
            .OrderByDescending(b => b["budgetNumber"].AsString, StringComparer.Ordinal).First();

        var page = await OpenDetailsAsync();
        await page.GotoAsync(locked["_id"].ToString()!);
        var message = await NextNotificationAsync(page, () => WritesAsync(page.Page, 0, () => page.Margin.PressAsync("5")));

        message.Should().Be("Oçamento bloqueado");
        (await Harness.New.SnapshotAsync(Cancellation)).DiffFrom(seeded).Should().BeEmpty("nothing written");
    }

    [Fact]
    public async Task The_PDF_saves_the_file_locks_the_page_and_sets_the_flag()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        var tasks = seeded.Collections["tasks"];
        // A complete budget without a job whose PDF was not downloaded yet, with tasks (the page waits for them).
        var budget = seeded.Collections["budgets"]
            .Where(b => b.GetValue("complete", false).AsBoolean && !b.GetValue("wasPdfDownloaded", false).AsBoolean
                        && !b.GetValue("hasGenerateJob", false).AsBoolean && tasks.Any(t => t["budgetId"] == b["_id"]))
            .OrderByDescending(b => b.GetValue("revision", 0).ToDouble()).ThenByDescending(b => b["budgetNumber"].AsString, StringComparer.Ordinal).First();
        var id = budget["_id"].ToString()!;
        var revision = budget.GetValue("revision", 0).ToDouble();
        var expectedName = revision != 0 ? $"Prop - {budget["budgetNumber"]} R{revision}.pdf" : $"Prop - {budget["budgetNumber"]}.pdf";
        try
        {
            var page = await OpenDetailsAsync();
            await page.GotoAsync(id);
            var download = await page.DownloadPdfAsync();
            var path = Path.Combine(Path.GetTempPath(), $"dib4t-e2e-{Guid.NewGuid():N}.pdf");
            await download.SaveAsAsync(path);
            var bytes = await File.ReadAllBytesAsync(path, Cancellation);
            File.Delete(path);
            await page.Unlock.WaitForAsync(new() { Timeout = 15_000 }); // complete + PDF downloaded: locked
            await page.Page.WaitForTimeoutAsync(300);
            var saved = await Harness.New.SnapshotAsync(Cancellation);

            System.Text.Encoding.Latin1.GetString(bytes).Should().StartWith("%PDF-1.3");
            download.SuggestedFilename.Should().Be(expectedName);
            saved.Collections["budgets"].Single(b => b["_id"].ToString() == id)["wasPdfDownloaded"].AsBoolean.Should().BeTrue();
            Except(saved, (c, d) => c == "budgets" && d["_id"].ToString() == id)
                .DiffFrom(Except(seeded, (c, d) => c == "budgets" && d["_id"].ToString() == id)).Should().BeEmpty("nothing else is written");
        }
        finally
        {
            await Harness.LoadSeedAsync(Cancellation);
        }
    }

    /// <summary>
    /// D24: "Importar" on the edited budget with <paramref name="target"/>'s number adds copies of its tasks to that
    /// (highest) revision and replaces its description; no task anywhere is deleted, the edited budget does not change,
    /// the page shows "Importado com sucesso".
    /// </summary>
    private async Task ImportIntoAsync(NewBudgetDetailsPage page, string id, BsonDocument target)
    {
        var before = await Harness.New.SnapshotAsync(Cancellation);
        var message = await NextNotificationAsync(page, () => WritesAsync(page.Page, 1, () => page.ImportAsync(target["budgetNumber"].AsString)));
        var after = await Harness.New.SnapshotAsync(Cancellation);

        message.Should().Be("Importado com sucesso");
        var own = before.Collections["tasks"].Count(t => t["budgetId"].ToString() == id);
        after.Collections["tasks"].Should().HaveCount(before.Collections["tasks"].Count + own, "copies added, nothing deleted");
        after.Collections["tasks"].Count(t => t["budgetId"] == target["_id"])
            .Should().Be(before.Collections["tasks"].Count(t => t["budgetId"] == target["_id"]) + own);
        Budget(after, id).Should().Be(Budget(before, id), "the open budget does not change");
        var receiving = after.Collections["budgets"].Single(b => b["_id"] == target["_id"]);
        receiving["description"].AsString.Should().Be(Description);
        (receiving["complete"].AsBoolean, receiving["wasPdfDownloaded"].AsBoolean).Should().Be((false, false));
        (await page.Tasks.CountAsync()).Should().Be(own, "the page still shows the open budget's own tasks");
    }

    /// <summary>Signed in, on a desktop screen.</summary>
    private async Task<NewBudgetDetailsPage> OpenDetailsAsync()
    {
        var session = await SignInAsync(new ViewportSize { Width = 1920, Height = 1080 });
        return new NewBudgetDetailsPage(session.Page);
    }

    /// <summary>
    /// Runs <paramref name="action"/> and waits until <paramref name="count"/> writes (non-GET API answers) arrived;
    /// with 0, waits a moment and checks that none was sent.
    /// </summary>
    private static async Task WritesAsync(IPage page, int count, Func<Task> action)
    {
        var seen = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnResponse(object? sender, IResponse response)
        {
            if (response.Request.Method != "GET" && response.Url.Contains("/api/", StringComparison.Ordinal) && Interlocked.Increment(ref seen) >= count)
            {
                done.TrySetResult();
            }
        }

        page.Response += OnResponse;
        try
        {
            await action();
            if (count > 0)
            {
                await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }
            else
            {
                await page.WaitForTimeoutAsync(1000);
                seen.Should().Be(0, "nothing is sent");
            }

            await page.WaitForTimeoutAsync(300); // the page applies the last answer
        }
        finally
        {
            page.Response -= OnResponse;
        }
    }

    private static async Task<string> NextNotificationAsync(NewBudgetDetailsPage page, Func<Task> action)
    {
        var before = await page.Notification.CountAsync();
        await action();
        var next = page.Notification.Nth(before);
        await next.WaitForAsync(new() { Timeout = 15_000 });
        return (await next.InnerTextAsync()).Trim();
    }

    private static string Budget(DbSnapshot snapshot, string id) =>
        snapshot.Collections["budgets"].Single(b => b["_id"].ToString() == id).ToJson(Canonical);

    private static List<BsonDocument> TasksOf(DbSnapshot snapshot, string id) =>
        [.. snapshot.Collections["tasks"].Where(t => t["budgetId"].ToString() == id)];

    private static DbSnapshot Others(DbSnapshot snapshot, string id) =>
        Except(snapshot, (collection, d) => (collection == "budgets" && d["_id"].ToString() == id) || (collection == "tasks" && d["budgetId"].ToString() == id));
}
