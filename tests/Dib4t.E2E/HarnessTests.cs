using Dib4t.E2E.Harness;
using Dib4t.E2E.Pages.Blazor;

namespace Dib4t.E2E;

/// <summary>
/// The E2E harness itself (PLAN.md §10 Phase 1, §11.7): the app starts, its database holds the seed backup, and the
/// page objects work. Feature scenarios build on this.
/// </summary>
public sealed class HarnessTests(E2EHarness harness) : E2ETest(harness)
{
    [Fact]
    public async Task The_database_holds_exactly_the_seed_backup()
    {
        var expected = Harness.Seed.ToSnapshot();

        var actual = await Harness.New.SnapshotAsync(Cancellation);

        actual.DocumentCount.Should().Be(Harness.Seed.DocumentCount, "every seed document is there");
        actual.DiffFrom(expected).Should().BeEmpty("the seed documents are unchanged (values, BSON types, field order)");
    }

    [Fact]
    public async Task New_app_starts_the_WebAssembly_client()
    {
        var session = await OpenAsync();
        var page = new NewAppPage(session.Page);

        var response = await page.GotoAsync("/");

        response!.Status.Should().Be(200);
        (await page.Heading.InnerTextAsync()).Should().Be("Sign in", "/ is the login page (PLAN.md §8.1)");
        session.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task New_app_shows_its_not_found_page_for_an_unknown_route()
    {
        var session = await OpenAsync();
        var page = new NewAppPage(session.Page);

        var response = await page.GotoAsync("/landing/does-not-exist");

        response!.Status.Should().Be(404);
        (await page.Heading.InnerTextAsync()).Should().Be("Página não encontrada");
    }
}
