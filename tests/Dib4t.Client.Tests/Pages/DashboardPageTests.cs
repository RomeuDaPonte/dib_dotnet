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
        _jobs.ClientCountsAsync(Arg.Any<int>()).Returns(call => ApiResult.Success(Clients(call.Arg<int>())));
        _jobs.ForInvoicingCostsAsync().Returns(ApiResult.Success<IReadOnlyList<JobCostPointResponse>>(
        [
            new("j1", "26-0002", "Metalúrgica do Ave", 5000, 3200.5, "Máquina de ensaio"),
            new("j2", "26-0009", "Cortiças Reunidas", 800, null),
            new("j3", null, null, 100, 40),
        ]));
    }

    [Fact]
    public async Task The_invoicing_bar_chart_shows_value_and_registered_cost_per_job_between_the_year_charts_and_the_pie()
    {
        var page = await RenderAsync("canSeeDashboard");

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-invoicing-chart]"));
        var chart = page.Find("[data-testid=dashboard-invoicing-chart]");
        chart.GetAttribute("data-jobs").Should().Be("26-0002|26-0009|?");
        chart.GetAttribute("data-values").Should().Be("5000,800,100");
        chart.GetAttribute("data-costs").Should().Be("3200.5,0,40", "a cost that is not a number is drawn as 0");
        System.Text.Json.JsonSerializer.Deserialize<string[][]>(chart.GetAttribute("data-hints")!).Should().BeEquivalentTo(
            new[] { new[] { "Metalúrgica do Ave", "Máquina de ensaio" }, ["Cortiças Reunidas"], [] },
            options => options.WithStrictOrdering(), "each budget number's hover text: the client, then the descriptive");
        page.WaitForAssertion(() => _context.JSInterop.Invocations.Should().Contain(i => i.Identifier == "import" && i.Arguments.Contains("./js/chartLabels.js")));
        page.Markup.IndexOf("dashboard-yearly-charts", StringComparison.Ordinal).Should().BeLessThan(page.Markup.IndexOf("dashboard-invoicing", StringComparison.Ordinal));
        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-chart]"));
        page.Markup.IndexOf("dashboard-invoicing", StringComparison.Ordinal).Should().BeLessThan(page.Markup.IndexOf("dashboard-chart\"", StringComparison.Ordinal));
        var bars = page.FindComponents<MudChart<double>>().Single(c => c.Instance.ChartSeries.Select(s => s.Name).SequenceEqual(Dashboard.InvoicingSeriesNames)).Instance;
        bars.ChartType.Should().Be(ChartType.Bar, "two bars per job, like the clients chart");
        bars.ChartSeries[0].Data.Values.Should().Equal(5000, 800, 100);
        bars.ChartSeries[1].Data.Values.Should().Equal(3200.5, 0, 40);
        bars.ChartOptions!.ChartPalette.Should().StartWith(Dashboard.InvoicingPalette);
        await _jobs.Received(1).ForInvoicingCostsAsync();
    }

    [Fact]
    public async Task No_job_for_invoicing_says_so_and_the_year_does_not_reload_it()
    {
        _jobs.ForInvoicingCostsAsync().Returns(ApiResult.Success<IReadOnlyList<JobCostPointResponse>>([]));

        var page = await RenderAsync("canSeeDashboard");
        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-invoicing-chart]").TextContent.Should().Contain("Sem obras para faturação."));
        var picker = page.FindComponent<MudSelect<int>>();
        await page.InvokeAsync(() => picker.Instance.ValueChanged.InvokeAsync(2024));

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-monthly]").GetAttribute("data-year").Should().Be("2024"));
        await _jobs.Received(1).ForInvoicingCostsAsync();
    }

    /// <summary>
    /// 15 clients "C01" … "C15" (in reverse order) where client i has i budgets and 16 − i jobs, plus one with jobs only
    /// and the year's last two digits as its jobs, so the year shows in the chart.
    /// </summary>
    private static IReadOnlyList<ClientCountsResponse> Clients(int year) =>
    [
        .. Enumerable.Range(1, 15).Reverse().Select(i => new ClientCountsResponse($"id{i}", $"C{i:00}", 16 - i, i)),
        new("idY", "Cliente com um nome muito comprido", year % 100, 0),
    ];

    [Fact]
    public async Task The_bar_chart_shows_the_12_clients_with_most_budgets_with_both_bars_by_default()
    {
        var page = await RenderAsync("canSeeDashboard");

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-bar-chart]"));
        await _jobs.Received(1).ClientCountsAsync(2027);
        var bars = page.Find("[data-testid=dashboard-bar-chart]");
        bars.GetAttribute("data-ranking").Should().Be("Budgets");
        bars.GetAttribute("data-clients").Should().Be("C15|C14|C13|C12|C11|C10|C09|C08|C07|C06|C05|C04");
        var chart = ClientsChart(page);
        chart.ChartSeries.Select(s => s.Name).Should().Equal(Dashboard.LineSeriesNames);
        chart.ChartSeries[0].Data.Values.Should().Equal(15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4);
        chart.ChartSeries[1].Data.Values.Should().Equal(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12);
        chart.ChartOptions!.ChartPalette.Should().StartWith(Dashboard.LinePalette, "budgets blue, jobs green as the line chart");
    }

    [Fact]
    public async Task The_toggle_ranks_by_jobs_without_asking_again_and_a_long_name_is_shortened()
    {
        var page = await RenderAsync("canSeeDashboard");
        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-bar-chart]"));

        var toggle = page.FindComponent<MudToggleGroup<Dashboard.ClientRanking>>();
        await page.InvokeAsync(() => toggle.Instance.ValueChanged.InvokeAsync(Dashboard.ClientRanking.Jobs));

        var bars = page.Find("[data-testid=dashboard-bar-chart]");
        bars.GetAttribute("data-ranking").Should().Be("Jobs");
        bars.GetAttribute("data-clients").Should().StartWith("Cliente com um nome muito comprido|C01|C02|").And.EndWith("|C11");
        bars.GetAttribute("data-jobs").Should().StartWith("27,15,14,");
        var chart = ClientsChart(page);
        chart.ChartLabels[0].Should().Be("Cliente com um…").And.HaveLength(Dashboard.ClientLabelLength - 1);
        await _jobs.Received(1).ClientCountsAsync(Arg.Any<int>());
    }

    [Fact]
    public void Top_leaves_out_clients_without_the_chosen_count_and_breaks_ties_by_the_other_then_the_name()
    {
        ClientCountsResponse[] clients = [new("1", "B", 1, 2), new("2", "A", 1, 2), new("3", "C", 5, 2), new("4", "D", 9, 0)];

        Dashboard.Top(clients, Dashboard.ClientRanking.Budgets).Select(c => c.Name).Should().Equal("C", "A", "B");
        Dashboard.Top(clients, Dashboard.ClientRanking.Jobs).Select(c => c.Name).Should().Equal("D", "C", "A", "B");
    }

    [Fact]
    public async Task A_year_without_clients_says_so()
    {
        _jobs.ClientCountsAsync(Arg.Any<int>()).Returns(ApiResult.Success<IReadOnlyList<ClientCountsResponse>>([]));

        var page = await RenderAsync("canSeeDashboard");

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-bar-chart]").TextContent.Should().Contain("Sem clientes neste ano."));
        page.FindComponents<MudChart<double>>().Should().NotContain(c => c.Instance.ChartType == ChartType.Bar && c.Instance.ChartSeries.Select(s => s.Name).SequenceEqual(Dashboard.LineSeriesNames));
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
        Dashboard.LineSeriesNames.Should().Equal("Orçamentos", "Obras criadas");
        chart.ChartSeries.Select(s => s.Name).Should().Equal(["Orçamentos 66", "Obras criadas 390"], "each legend entry ends in the year's total");
        chart.ChartSeries[0].Data.Values.Should().Equal(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
        chart.ChartOptions!.ChartPalette.Should().StartWith(["#1e88e5", "#008000"], "the budgets line is blue, the jobs line green");
    }

    [Fact]
    public async Task The_year_dropdown_lists_the_years_newest_first_down_to_2020_and_a_new_year_reloads_the_line_chart()
    {
        var page = await RenderAsync("canSeeDashboard");
        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-line-chart]"));

        var picker = page.FindComponent<MudSelect<int>>();
        page.Find("[data-testid=dashboard-monthly] input").GetAttribute("value").Should().Be("2027");
        picker.Instance.AdornmentIcon.Should().Be(Icons.Material.Filled.CalendarMonth);
        Dashboard.Years(2027).Should().Equal(2027, 2026, 2025, 2024, 2023, 2022, 2021, 2020);

        await page.InvokeAsync(() => picker.Instance.ValueChanged.InvokeAsync(2024));

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-line-chart]").GetAttribute("data-jobs").Should().StartWith("24,25,"));
        await _jobs.Received(1).MonthlyCountsAsync(2024);
        await _jobs.Received(1).ClientCountsAsync(2024);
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

    [Fact]
    public async Task The_compare_dropdown_is_empty_at_first_and_offers_every_year_but_the_chosen_one()
    {
        var page = await RenderAsync("canSeeDashboard");
        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-line-chart]"));

        page.Find("[data-testid=dashboard-line-chart]").HasAttribute("data-compare-year").Should().BeFalse("no year to compare");
        LineChart(page).ChartSeries.Should().HaveCount(2, "without a comparison the chart is as before");
        LineChart(page).ChartOptions!.ChartPalette.Should().StartWith(Dashboard.LinePalette);
        Dashboard.CompareYears(2027, 2027).Should().Equal(2026, 2025, 2024, 2023, 2022, 2021, 2020);
        Dashboard.CompareYears(2027, 2024).Should().Equal(2027, 2026, 2025, 2023, 2022, 2021, 2020);
        await _jobs.Received(1).MonthlyCountsAsync(Arg.Any<int>());
    }

    [Fact]
    public async Task A_compared_year_adds_its_budgets_and_jobs_lines_with_their_totals_to_the_line_chart_only()
    {
        var page = await RenderAsync("canSeeDashboard");
        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-line-chart]"));

        var compare = page.FindComponent<MudSelect<int?>>();
        await page.InvokeAsync(() => compare.Instance.ValueChanged.InvokeAsync(2025));

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-line-chart]").GetAttribute("data-compare-jobs").Should().StartWith("25,26,"));
        await _jobs.Received(1).MonthlyCountsAsync(2025);
        await _jobs.DidNotReceive().ClientCountsAsync(2025);
        var chart = LineChart(page);
        chart.ChartSeries.Select(s => s.Name).Should().Equal("Orçamentos 2027 · 66", "Obras criadas 2027 · 390", "Orçamentos 2025 · 66", "Obras criadas 2025 · 366");
        chart.ChartSeries[3].Data.Values.Should().StartWith([25, 26]);
        chart.ChartOptions!.ChartPalette.Should().StartWith(Dashboard.ComparePalette);
        ClientsChart(page).ChartSeries.Should().HaveCount(2);

        await page.InvokeAsync(() => compare.Instance.ValueChanged.InvokeAsync(null));

        page.WaitForAssertion(() => LineChart(page).ChartSeries.Select(s => s.Name).Should().Equal("Orçamentos 66", "Obras criadas 390"));
        LineChart(page).ChartOptions!.ChartPalette.Should().StartWith(Dashboard.LinePalette);
    }

    [Fact]
    public async Task Choosing_the_compared_year_above_ends_the_comparison()
    {
        var page = await RenderAsync("canSeeDashboard");
        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-line-chart]"));
        await page.InvokeAsync(() => page.FindComponent<MudSelect<int?>>().Instance.ValueChanged.InvokeAsync(2025));
        page.WaitForAssertion(() => LineChart(page).ChartSeries.Should().HaveCount(4));

        await page.InvokeAsync(() => page.FindComponent<MudSelect<int>>().Instance.ValueChanged.InvokeAsync(2025));

        page.WaitForAssertion(() => page.Find("[data-testid=dashboard-monthly]").GetAttribute("data-year").Should().Be("2025"));
        page.WaitForAssertion(() => LineChart(page).ChartSeries.Select(s => s.Name).Should().Equal("Orçamentos 66", "Obras criadas 366"));
        page.Find("[data-testid=dashboard-line-chart]").HasAttribute("data-compare-year").Should().BeFalse("no year to compare");
    }

    private static MudChart<double> LineChart(IRenderedComponent<Dashboard> page) =>
        page.FindComponents<MudChart<double>>().Single(c => c.Instance.ChartType == ChartType.Line).Instance;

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
        page.Find("[data-testid=dashboard-chart-title]").TextContent.Should().Be("Obras validadas por teste");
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

    /// <summary>The clients bar chart (the invoicing chart is a bar chart too: told apart by its series).</summary>
    private static MudChart<double> ClientsChart(IRenderedComponent<Dashboard> page) =>
        page.FindComponents<MudChart<double>>().Single(c => c.Instance.ChartType == ChartType.Bar
            && c.Instance.ChartSeries.Select(s => s.Name).SequenceEqual(Dashboard.LineSeriesNames)).Instance;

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
