using System.Text.Json;
using Dib4t.E2E.Harness;
using Dib4t.E2E.Pages.Blazor;
using MongoDB.Bson;

namespace Dib4t.E2E;

/// <summary>
/// Dashboard (PLAN.md §7.3, §10 Phase 5 step 1): the page asks the counters of the browser's current year, which are
/// the seed's own count for the year in Europe/Lisbon (D10), and shows the legend "3º teste", "2º teste", "1º teste" in
/// that order, without a slice of 0. Nothing is written.
/// </summary>
public sealed class DashboardTests(E2EHarness harness) : E2ETest(harness)
{
    private static readonly string[] Slices = ["3º teste", "2º teste", "1º teste"];

    [Fact]
    public async Task The_page_asks_and_shows_the_counters_of_the_current_year()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        var session = await SignInAsync();
        var dashboard = new NewDashboardPage(session.Page);

        var load = await dashboard.GotoAsync();
        var texts = await dashboard.TextsAsync();

        var year = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.Local).Year;
        (load.Path, load.Status).Should().Be(($"/api/job/getValidTryOnFirstTestCountersByYear/{year}", 200), "the browser's year");
        var lisbon = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        var started = seeded.Collections["jobs"]
            .Where(j => j.GetValue("state", BsonNull.Value) is BsonString { Value: "Para faturação" or "Faturada" } && j.GetValue("startDate", BsonNull.Value).IsValidDateTime)
            .Where(j => TimeZoneInfo.ConvertTimeFromUtc(j["startDate"].ToUniversalTime(), lisbon).Year == year)
            .Select(j => j.GetValue("assemblyStatistic", new BsonDocument()).AsBsonDocument.GetValue("validTryOnFirstTest", BsonNull.Value))
            .ToList();
        var answer = JsonElement.Parse(load.Json);
        (answer.GetProperty("oneCounter").GetInt32(), answer.GetProperty("twoCounter").GetInt32(), answer.GetProperty("threeCounter").GetInt32())
            .Should().Be((started.Count(v => v == "1"), started.Count(v => v == "2"), started.Count(v => v == "3")), "the seed's jobs of {0}", year);

        // The legend leaves out a slice of 0.
        texts.Should().Equal(Slices.Where((_, i) => i switch
        {
            0 => answer.GetProperty("threeCounter").GetInt32() > 0,
            1 => answer.GetProperty("twoCounter").GetInt32() > 0,
            _ => answer.GetProperty("oneCounter").GetInt32() > 0,
        }));
        (await Harness.New.SnapshotAsync(Cancellation)).DiffFrom(seeded).Should().BeEmpty("nothing is written");
    }

    /// <summary>A year without counted jobs: the pie of only zeros draws nothing (no slice, no legend, no text).</summary>
    [Fact]
    public async Task Only_zeros_draw_nothing()
    {
        var session = await OpenAsync();
        await session.Page.RouteAsync("**/api/job/getValidTryOnFirstTestCountersByYear/**", route => route.FulfillAsync(new()
        {
            Status = 200,
            ContentType = "application/json; charset=utf-8",
            Body = """{"oneCounter":0,"twoCounter":0,"threeCounter":0}""",
        }));
        await new NewLoginPage(session.Page).GotoAsync();
        await new NewLoginPage(session.Page).LoginAsync(FixtureUser, FixturePassword);

        (await new NewDashboardPage(session.Page).GotoEmptyAsync()).Should().BeEmpty("no text is drawn");
    }
}
