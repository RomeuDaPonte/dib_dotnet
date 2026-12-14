using System.Diagnostics;
using Dib4t.E2E.Harness;
using Dib4t.E2E.Pages.Blazor;
using Microsoft.Playwright;
using MongoDB.Bson;

namespace Dib4t.E2E;

/// <summary>
/// Readings (PLAN.md §7.4, §10 Phase 5 step 2): a "scanner" (keystrokes into the focused field, no click, Enter) reads
/// a billed job, then a job in production, then a number without a job. Each read asks
/// <c>/api/job/getByBudgetNumber/:number</c>, shows the state in its color (red for "Faturada"/"Para faturação", green
/// otherwise; nothing for no job), clears the field, closes after about 3 s and leaves the focus in the field for the
/// next scan. An Enter on the empty field fails ("Algo deu errado", the dialog stays until "Sair"). Nothing is written.
/// </summary>
public sealed class ReadingsTests(E2EHarness harness) : E2ETest(harness)
{
    private const string NoJobNumber = "99-9999";

    [Fact]
    public async Task Scans_show_the_state_in_its_color_and_close_after_3_seconds()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        seeded.Collections["budgets"].Should().NotContain(b => b["budgetNumber"] == NoJobNumber);
        var billed = Number(seeded, j => j["state"] is BsonString { Value: "Faturada" or "Para faturação" });
        var inProduction = Number(seeded, j => j["state"] is BsonString { Value: "Maquinação" or "Montagem" or "Desenvolvimento" });
        string[] numbers = [billed, inProduction, NoJobNumber];

        var session = await SignInAsync();
        var readings = new NewReadingsPage(session.Page);
        await readings.GotoAsync();
        var reads = new List<Reading>();
        foreach (var number in numbers)
        {
            reads.Add(await ScanAsync(readings, number));
        }

        reads.Select(r => (r.Path, r.Status)).Should().Equal(numbers.Select(n => ("/api/job/getByBudgetNumber/" + n, 200)));
        reads.Select(r => (r.State, r.Color)).Should().Equal(
            (ExpectedState(seeded, billed), "rgb(255, 0, 0)"), (ExpectedState(seeded, inProduction), "rgb(0, 128, 0)"), (string.Empty, "rgb(0, 128, 0)"));
        reads[2].EmptyBody.Should().BeTrue("an empty 200 for a number without a job");
        reads.Should().OnlyContain(r => r.FieldAfter.Length == 0 && r.FocusedAfter, "cleared and focused for the next scan");
        foreach (var read in reads)
        {
            read.OpenFor.TotalSeconds.Should().BeInRange(2.5, 5.5, "closed about 3 s after the answer");
        }

        (await Harness.New.SnapshotAsync(Cancellation)).DiffFrom(seeded).Should().BeEmpty("nothing is written");
    }

    [Fact]
    public async Task An_enter_on_the_empty_field_fails_and_keeps_the_dialog_until_Sair()
    {
        var session = await SignInAsync();
        var readings = new NewReadingsPage(session.Page);
        await readings.GotoAsync();

        var response = await session.Page.RunAndWaitForResponseAsync(() => session.Page.Keyboard.PressAsync("Enter"),
            r => r.Url.Contains("/api/job/", StringComparison.OrdinalIgnoreCase));
        await session.Page.GetByText("Algo deu errado", new() { Exact = true }).First.WaitForAsync();
        await session.Page.WaitForTimeoutAsync(4_000);

        new Uri(response.Url).AbsolutePath.Should().Be("/api/job/getByBudgetNumber/");
        response.Status.Should().BeGreaterThanOrEqualTo(400);
        (await readings.State.CountAsync()).Should().Be(1, "the dialog stays open after a failure");
        await session.Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Sair" }).ClickAsync(); // not the menu's logout
        await readings.State.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 5_000 });
    }

    /// <summary>A scan: keystrokes into whatever has the focus (no click), then Enter; the dialog until it closes.</summary>
    private static async Task<Reading> ScanAsync(NewReadingsPage readings, string number)
    {
        var page = readings.Page;
        var response = await page.RunAndWaitForResponseAsync(async () =>
        {
            await page.Keyboard.TypeAsync(number);
            await page.Keyboard.PressAsync("Enter");
        }, r => r.Url.Contains("/api/job/getByBudgetNumber/", StringComparison.OrdinalIgnoreCase));
        var answered = Stopwatch.StartNew();
        var body = await response.TextAsync();
        await readings.State.WaitForAsync(new() { State = WaitForSelectorState.Attached }); // an empty state has no size
        await page.WaitForTimeoutAsync(500); // the state is rendered from the answer
        var state = (await readings.State.TextContentAsync() ?? string.Empty).Trim();
        var color = await readings.State.EvaluateAsync<string>("e => getComputedStyle(e).color");
        await readings.State.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 8_000 });
        var openFor = answered.Elapsed;
        await page.WaitForTimeoutAsync(500); // focus restore after the close transition
        return new Reading(new Uri(response.Url).AbsolutePath, response.Status, body.Length == 0, state, color, openFor,
            await readings.Field.InputValueAsync(), await readings.Field.EvaluateAsync<bool>("e => e === document.activeElement"));
    }

    /// <summary>The number of the first seeded job (natural order) matching <paramref name="match"/>.</summary>
    private static string Number(DbSnapshot seed, Func<BsonDocument, bool> match)
    {
        var budgets = seed.Collections["budgets"].ToDictionary(b => b["_id"]);
        return seed.Collections["jobs"].Where(match)
            .Select(j => budgets.TryGetValue(j.GetValue("budget", BsonNull.Value), out var b) ? b["budgetNumber"].AsString : null)
            .First(n => n is not null)!;
    }

    /// <summary><c>getByBudgetNumber</c>: the first job (natural order) whose budget has the number.</summary>
    private static string ExpectedState(DbSnapshot seed, string number)
    {
        var budgets = seed.Collections["budgets"].ToDictionary(b => b["_id"]);
        return seed.Collections["jobs"].First(j => budgets.TryGetValue(j.GetValue("budget", BsonNull.Value), out var b)
            && b["budgetNumber"] == number)["state"].AsString;
    }

    private sealed record Reading(string Path, int Status, bool EmptyBody, string State, string Color, TimeSpan OpenFor, string FieldAfter, bool FocusedAfter);
}
