using Dib4t.Application.Budgets;
using Dib4t.Application.Common;
using Dib4t.Application.Entities;
using Dib4t.Application.Jobs;
using Dib4t.Application.Nas;
using Dib4t.Application.Printing;
using Dib4t.Application.Settings;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Dib4t.Application.Tests.Jobs;

/// <summary><c>GET getMonthlyCountsByYear/:year</c>: the dashboard's line chart (jobs created and new budgets per month).</summary>
public sealed class JobMonthlyCountsTests
{
    private static readonly int[] JobCounts = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
    private static readonly int[] BudgetCounts = [12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1];

    private readonly IJobRepository _jobs = Substitute.For<IJobRepository>();
    private readonly IBudgetRepository _budgets = Substitute.For<IBudgetRepository>();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private JobsService Service => new(_budgets, Substitute.For<IBudgetTaskRepository>(), Substitute.For<IEntityRepository>(), _jobs,
        Substitute.For<IPrinterSettingsRepository>(), Substitute.For<INasFileShare>(), Substitute.For<ILabelPrinter>(),
        new FakeTimeProvider(), Options.Create(new AppOptions { TimeZone = "Europe/Lisbon" }), new RecordingLogger<JobsService>());

    [Fact]
    public async Task The_months_are_Lisbon_calendar_months_and_both_counts_come_back()
    {
        IReadOnlyList<DateTime>? jobBoundaries = null, budgetBoundaries = null;
        _jobs.CountStartedByIntervalAsync(Arg.Do<IReadOnlyList<DateTime>>(b => jobBoundaries = b), Arg.Any<CancellationToken>()).Returns(JobCounts);
        _budgets.CountNewByIntervalAsync(Arg.Do<IReadOnlyList<DateTime>>(b => budgetBoundaries = b), Arg.Any<CancellationToken>()).Returns(BudgetCounts);

        var counted = await Service.CountMonthlyAsync(2026, Cancellation);

        counted.Value!.Jobs.Should().Equal(JobCounts);
        counted.Value.Budgets.Should().Equal(BudgetCounts);
        jobBoundaries.Should().HaveCount(13).And.Equal(budgetBoundaries);
        jobBoundaries![0].Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), "Lisbon is UTC+0 in winter");
        jobBoundaries[4].Should().Be(new DateTime(2026, 4, 30, 23, 0, 0, DateTimeKind.Utc), "1 May 00:00 in Lisbon summer time (UTC+1)");
        jobBoundaries[12].Should().Be(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        jobBoundaries.Should().OnlyContain(b => b.Kind == DateTimeKind.Utc);
    }

    [Theory]
    [InlineData(1899)]
    [InlineData(9999)]
    public async Task A_year_out_of_range_is_a_400_and_nothing_is_counted(int year)
    {
        var counted = await Service.CountMonthlyAsync(year, Cancellation);

        counted.Error!.Kind.Should().Be(ErrorKind.Validation);
        _jobs.ReceivedCalls().Should().BeEmpty();
        _budgets.ReceivedCalls().Should().BeEmpty();
    }
}
