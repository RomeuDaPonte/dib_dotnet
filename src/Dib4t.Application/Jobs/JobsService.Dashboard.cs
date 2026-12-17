using Dib4t.Application.Common;
using Microsoft.Extensions.Logging;

namespace Dib4t.Application.Jobs;

/// <summary>The dashboard's route (legacy <c>GET getValidTryOnFirstTestCountersByYear/:year</c>, PLAN.md §6, §7.3).</summary>
public sealed partial class JobsService
{
    /// <summary>
    /// <c>GET getValidTryOnFirstTestCountersByYear/:year</c>: the jobs in "Para faturação" or "Faturada" started in the
    /// year, by <c>assemblyStatistic.validTryOnFirstTest</c> "1", "2", "3" (checked against
    /// <c>tests/fixtures/golden/jobs/job-dashboard-golden.json</c>). The year is the whole calendar year in the
    /// company's zone (D10 fixed, <see cref="DashboardYear"/>). A year legacy reads as an Invalid Date is its
    /// CastError: the 500 (D16), nothing queried.
    /// </summary>
    public async Task<Result<ValidTryCounters>> CountValidTryOnFirstTestAsync(string year, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(year);
        if (DashboardYear.Range(year, options.Value.FindTimeZone() ?? TimeZoneInfo.Utc) is not { } range)
        {
            const string Reason = "CastError: Cast to date failed for value \"Invalid Date\" (type Date) at path \"startDate\" for model \"Job\"";
            LogCountersRefused(year, Reason);
            return new Error(ErrorKind.Failure, LegacyMessages.SomethingFailed) { Reason = Reason };
        }

        return await jobs.CountValidTryOnFirstTestAsync(range.From, range.To, cancellationToken);
    }

    /// <summary>The first and last year <see cref="CountMonthlyAsync"/> accepts.</summary>
    public const int FirstChartYear = 1900, LastChartYear = 9998;

    /// <summary>
    /// The dashboard's line chart: for each month of <paramref name="year"/> (in the company's zone), the jobs created
    /// (<c>startDate</c>) and the new budgets (revision 0, by <c>date</c>). A year outside
    /// <see cref="FirstChartYear"/>–<see cref="LastChartYear"/> is a 400.
    /// </summary>
    public async Task<Result<MonthlyCounts>> CountMonthlyAsync(int year, CancellationToken cancellationToken)
    {
        if (year is < FirstChartYear or > LastChartYear)
        {
            return new Error(ErrorKind.Validation, $"O ano deve estar entre {FirstChartYear} e {LastChartYear}.");
        }

        var zone = options.Value.FindTimeZone() ?? TimeZoneInfo.Utc;
        var boundaries = Enumerable.Range(0, 13)
            .Select(i => TimeZoneInfo.ConvertTimeToUtc(new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddMonths(i), zone))
            .ToArray();
        var createdJobs = await jobs.CountStartedByIntervalAsync(boundaries, cancellationToken);
        var newBudgets = await budgets.CountNewByIntervalAsync(boundaries, cancellationToken);
        return new MonthlyCounts(createdJobs, newBudgets);
    }

    [LoggerMessage(EventId = 173, Level = LogLevel.Warning, Message = "Dashboard counters of the year {Year} not counted (legacy 500): {Reason}")]
    private partial void LogCountersRefused(string year, string reason);
}
