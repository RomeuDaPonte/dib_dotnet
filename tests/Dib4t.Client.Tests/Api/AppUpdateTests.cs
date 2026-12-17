using System.Net;
using Bunit;
using Dib4t.Client.Api;
using Dib4t.Client.Components;
using Dib4t.Client.Layout;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;

namespace Dib4t.Client.Tests.Api;

/// <summary>A deploy while the page is open is noticed and applied without a hard refresh (AppBuildTexts).</summary>
public sealed class AppUpdateTests
{
    private const string PageBuild = "aaaaaaaaaaaaaaaa";
    private const string NewBuild = "bbbbbbbbbbbbbbbb";

    [Fact]
    public async Task An_answer_from_another_build_makes_an_update_available_once()
    {
        await using var context = Context(PageBuild);
        var update = context.Services.GetRequiredService<AppUpdate>();
        var raised = 0;
        update.Available += () => raised++;

        await update.ObserveAsync(PageBuild);
        update.IsAvailable.Should().BeFalse();

        await update.ObserveAsync(NewBuild);
        await update.ObserveAsync(NewBuild);
        update.IsAvailable.Should().BeTrue();
        raised.Should().Be(1);
    }

    [Theory]
    [InlineData(null, NewBuild)]
    [InlineData(PageBuild, null)]
    [InlineData(PageBuild, "")]
    public async Task Without_both_build_ids_nothing_happens(string? pageBuild, string? serverBuild)
    {
        await using var context = Context(pageBuild);
        var update = context.Services.GetRequiredService<AppUpdate>();

        await update.ObserveAsync(serverBuild);

        update.IsAvailable.Should().BeFalse();
    }

    [Fact]
    public async Task The_handler_passes_the_build_header_of_every_answer_on()
    {
        await using var context = Context(PageBuild);
        var update = context.Services.GetRequiredService<AppUpdate>();
#pragma warning disable CA2000 // the HttpClient disposes the handler chain
        using var client = new HttpClient(new BuildCheckHandler(update) { InnerHandler = new StubHandler(NewBuild) })
#pragma warning restore CA2000
        {
            BaseAddress = new Uri("http://localhost/"),
        };

        using var response = await client.GetAsync(new Uri("api/budget", UriKind.Relative), Xunit.TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        update.IsAvailable.Should().BeTrue();
    }

    [Fact]
    public async Task The_notice_offers_the_update_and_the_next_navigation_loads_the_new_version()
    {
        await using var context = Context(PageBuild);
        var update = context.Services.GetRequiredService<AppUpdate>();
        var layout = context.Render<MainLayout>();
        var navigation = context.Services.GetRequiredService<BunitNavigationManager>();

        navigation.NavigateTo("landing/job");
        navigation.History.First().Options.ForceLoad.Should().BeFalse("no update yet: a normal in-app navigation");

        await layout.InvokeAsync(() => update.ObserveAsync(NewBuild));

        layout.WaitForAssertion(() => layout.Markup.Should().Contain(AppUpdateNotice.Message).And.Contain(AppUpdateNotice.Action));
        navigation.NavigateTo("landing/budget");
        // The in-app navigation is stopped and replaced by a full page load from the server (the new version).
        navigation.History.Should().ContainSingle(entry => entry.Uri.EndsWith("landing/budget", StringComparison.Ordinal)
            && entry.Options.ForceLoad && entry.State == NavigationState.Succeeded);
        navigation.History.Should().ContainSingle(entry => entry.Uri.EndsWith("landing/budget", StringComparison.Ordinal)
            && !entry.Options.ForceLoad && entry.State == NavigationState.Prevented);
    }

    private static ClientTestContext Context(string? pageBuild)
    {
        var context = new ClientTestContext();
        context.JSInterop.SetupModule(AppUpdate.Module).Setup<string?>("loadedBuild").SetResult(pageBuild);
        return context;
    }

    private sealed class StubHandler(string build) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Headers.Add("x-dib4t-build", build);
            return Task.FromResult(response);
        }
    }
}
