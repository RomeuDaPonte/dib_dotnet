using System.Net;
using Bunit;
using Dib4t.Client.Api;
using Dib4t.Client.Pages.Landing;
using Dib4t.Contracts.Jobs;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NSubstitute;

namespace Dib4t.Client.Tests.Pages;

/// <summary>The dashboard (legacy <c>components/dashboard/dashboardIndex.jsx</c>) against a substituted job API.</summary>
public sealed class DashboardPageTests : IAsyncDisposable
{
    private readonly ClientTestContext _context = new();
    private readonly IJobApi _jobs = Substitute.For<IJobApi>();

    public DashboardPageTests()
    {
        _context.Services.AddSingleton(_jobs);
        // 31 December 23:30 UTC is already 2027 in Madrid: the year is the browser's local one (legacy getFullYear()).
        _context.Services.AddSingleton<TimeProvider>(new FixedTime(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid")));
        _jobs.ValidTryOnFirstTestCountersAsync(Arg.Any<int>()).Returns(ApiResult.Success(new ValidTryCountersResponse(7, 2, 1)));
        _jobs.MonthlyCountsAsync(Arg.Any<int>()).Returns(call => ApiResult.Success(Monthly(call.Arg<int>())));
    }

    /// <summary>Counts that say which year they are for: jobs = year % 100 + month index, budgets = month index.</summary>
    private static MonthlyCountsResponse Monthly(int year) =>
        new([.. Enumerable.Range(0, 12).Select(m => (year % 100) + m)], [.. Enumerable.Range(0, 12)]);

    [Fact]
    public async Task The_line_chart_shows_jobs_in_green_and_budgets_per_month_of_the_local_year_above_the_pie()
    {
        var page = await RenderAsync("canSeeDashboard");

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-line-chart]").GetAttribute("data-jobs").Should().Be("27,28,29,30,31,32,33,34,35,36,37,38"));
        await _jobs.Received(1).MonthlyCountsAsync(2027);
        page.Find("[data-testid=dashboard-monthly]").GetAttribute("data-year").Should().Be("2027");
        page.Markup.IndexOf("dashboard-monthly", StringComparison.Ordinal).Should().BeLessThan(page.Markup.IndexOf("dashboard-chart\"", StringComparison.Ordinal));
        var chart = page.FindComponents<MudChart<double>>().First(c => c.Instance.ChartType == ChartType.Line).Instance;
        chart.ChartLabels.Should().Equal(Dashboard.Months);
        chart.ChartSeries.Select(s => s.Name).Should().Equal(Dashboard.LineSeriesNames);
        chart.ChartSeries[1].Data.Values.Should().Equal(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
        chart.ChartOptions!.ChartPalette[0].Should().Be("#008000", "the jobs line is green");
    }

    [Fact]
    public async Task The_year_picker_opens_on_the_years_only_and_a_new_year_reloads_the_line_chart()
    {
        var page = await RenderAsync("canSeeDashboard");
        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-line-chart]"));

        var picker = page.FindComponent<MudDatePicker>();
        (picker.Instance.OpenTo, picker.Instance.FixMonth, picker.Instance.FixDay).Should().Be((OpenTo.Year, (int?)1, (int?)1));
        page.Find("[data-testid=dashboard-monthly] input").GetAttribute("value").Should().Be("2027", "only the year is shown");
        picker.Instance.AdornmentIcon.Should().Be(Icons.Material.Filled.CalendarMonth);

        await page.InvokeAsync(() => picker.Instance.DateChanged.InvokeAsync(new DateTime(2024, 1, 1)));

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-line-chart]").GetAttribute("data-jobs").Should().StartWith("24,25,"));
        await _jobs.Received(1).MonthlyCountsAsync(2024);
        page.Find("[data-testid=dashboard-monthly]").GetAttribute("data-year").Should().Be("2024");
        await _jobs.Received(1).ValidTryOnFirstTestCountersAsync(Arg.Any<int>());
    }

    [Fact]
    public async Task A_failed_line_chart_shows_no_line_chart_but_the_pie()
    {
        _jobs.MonthlyCountsAsync(Arg.Any<int>()).Returns(ApiResult.Failure<MonthlyCountsResponse>(HttpStatusCode.BadRequest, "O ano deve estar entre 1900 e 9998."));

        var page = await RenderAsync("canSeeDashboard");

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-chart]"));
        page.FindAll("[data-testid=dashboard-line-chart]").Should().BeEmpty();
    }

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    [Fact]
    public async Task The_pie_has_the_expected_slices_order_and_colors_for_the_local_year()
    {
        var page = await RenderAsync("canSeeDashboard");

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-chart]").GetAttribute("data-counters").Should().Be("1,2,7", "3º, 2º, 1º teste"));
        await _jobs.Received(1).ValidTryOnFirstTestCountersAsync(2027);
        Dashboard.Labels.Should().Equal("3º teste", "2º teste", "1º teste");
        Dashboard.Palette.Should().Equal("#ff0000", "#ffa500", "#008000");
        var chart = page.FindComponents<MudChart<double>>().Single(c => c.Instance.ChartType == ChartType.Pie).Instance;
        (chart.ChartType, chart.LegendPosition).Should().Be((ChartType.Pie, Position.Right));
        chart.ChartLabels.Should().Equal(Dashboard.Labels);
        chart.ChartSeries.Should().ContainSingle().Which.Data.Values.Should().Equal(1, 2, 7);
        chart.ChartOptions!.ChartPalette.Should().Equal(Dashboard.Palette);
    }

    [Fact]
    public async Task Only_zeros_draw_nothing_as_google_charts()
    {
        _jobs.ValidTryOnFirstTestCountersAsync(Arg.Any<int>()).Returns(ApiResult.Success(new ValidTryCountersResponse(0, 0, 0)));

        var page = await RenderAsync("canSeeDashboard");

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-chart]").GetAttribute("data-counters").Should().Be("0,0,0"));
        page.FindComponents<MudChart<double>>().Should().NotContain(c => c.Instance.ChartType == ChartType.Pie);
        page.Find("[data-testid=dashboard-chart]").TextContent.Trim().Should().BeEmpty();
    }

    [Fact]
    public async Task Nothing_is_shown_while_loading_or_after_a_failure()
    {
        _jobs.ValidTryOnFirstTestCountersAsync(Arg.Any<int>()).Returns(ApiResult.Failure<ValidTryCountersResponse>(HttpStatusCode.InternalServerError, "Something failed."));

        var page = await RenderAsync("canSeeDashboard");

        page.WaitForAssertion(() => _jobs.ReceivedCalls().Should().Contain(c => c.GetMethodInfo().Name == nameof(IJobApi.ValidTryOnFirstTestCountersAsync)));
        page.FindAll("[data-testid=dashboard-chart]").Should().BeEmpty();
    }

    [Fact]
    public async Task Without_the_dashboard_role_the_page_asks_nothing()
    {
        var page = await RenderAsync("canSeeObras");

        page.Markup.Should().Contain(Dib4t.SharedKernel.Auth.AuthTexts.NoPermission);
        _jobs.ReceivedCalls().Should().BeEmpty();
    }

    private async Task<IRenderedComponent<Dashboard>> RenderAsync(string role)
    {
        _context.StorageModule.Setup<string?>("getToken").SetResult(ClientTestContext.Token("Ana Administradora", role));
        await _context.Session.GetAuthenticationStateAsync();
        return _context.Render<Dashboard>();
    }

    private sealed class FixedTime(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => zone;
    }
}
