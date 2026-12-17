using Dib4t.Application.Budgets;
using Dib4t.Application.Settings;
using Dib4t.Domain.Jobs;
using Dib4t.SharedKernel;
using Dib4t.SharedKernel.Calculations;
using Dib4t.SharedKernel.Vocabulary;

namespace Dib4t.Application.Jobs;

/// <summary>A job of the dashboard's invoicing chart: its value (the create dialog's price) and its registered cost so far.</summary>
/// <param name="JobId">The job's <c>_id</c>.</param>
/// <param name="BudgetNumber">Its budget's number (the chart's label); <c>null</c> when the budget is gone.</param>
/// <param name="ClientName">Its budget's client's name; <c>null</c> when gone.</param>
/// <param name="FinalPrice">The value given when the job was created (<c>finalPrice</c>).</param>
/// <param name="Registered">The job details page's registered cost (the wrench box); <c>null</c> when it is not a number there (NaN).</param>
/// <param name="Descriptive">Its budget's descriptive (short title); <c>null</c> when gone or missing.</param>
public sealed record JobCostPoint(string JobId, string? BudgetNumber, string? ClientName, double FinalPrice, double? Registered, string? Descriptive = null);

/// <summary>
/// The dashboard's invoicing chart (not in legacy): every job in "Para faturação" with its value and the registered
/// cost the job details page shows (<see cref="JobCostCalculations.Registered"/> on the budget's tasks, the job's
/// registered values and the hourly prices, as <c>JobDetailsState</c> reads them).
/// </summary>
public sealed class JobCostsService(IJobRepository jobs, IBudgetTaskRepository tasks, IPricesRepository prices)
{
    /// <summary>The jobs in "Para faturação", by budget number.</summary>
    public async Task<IReadOnlyList<JobCostPoint>> ListForInvoicingAsync(CancellationToken cancellationToken)
    {
        var list = await jobs.ListAsync(JobFilter.InState(JobStates.ForInvoicing), int.MaxValue, cancellationToken);
        var hourly = Hourly(await prices.FindAsync(cancellationToken));
        var points = new List<JobCostPoint>(list.Count);
        foreach (var populated in list)
        {
            var job = populated.Job;
            var budgetTasks = job.BudgetId is { } budgetId ? await tasks.ListByBudgetAsync(budgetId, cancellationToken) : [];
            var costTasks = budgetTasks.Select(t => new CostTask(t.TaskType, t.Quantity ?? double.NaN, t.UnitPrice ?? double.NaN)).ToList();
            var registered = JobCostCalculations.Registered(costTasks, Values(job), hourly);
            points.Add(new JobCostPoint(job.Id, populated.Budget?.Budget.BudgetNumber, populated.Budget?.Client?.Name?.Trim(), job.FinalPrice,
                double.IsFinite(registered) ? registered : null, populated.Budget?.Budget.Descriptive?.Trim()));
        }

        return [.. points.OrderBy(p => p.BudgetNumber ?? string.Empty, StringComparer.Ordinal).ThenBy(p => p.JobId, StringComparer.Ordinal)];
    }

    /// <summary>The job's registered values as the details page loads them (a missing statistic: undefined hours).</summary>
    public static JobCostValues Values(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new JobCostValues(
            job.DevStatistic is { } dev ? Of(dev.NumberOfHoursUsed) : JsValue.Undefined,
            job.MachiningStatistic is { } machining ? Of(machining.Hours.NumberOfHoursUsed) : JsValue.Undefined,
            job.AssemblyStatistic is { } assembly ? Of(assembly.Hours.NumberOfHoursUsed) : JsValue.Undefined,
            Of(job.Components),
            Of(job.Automation),
            Of(job.Materials),
            Of(job.Others),
            Of(job.CostNonQuality));
    }

    /// <summary>The hourly prices by task type (<c>GET /api/prices</c> as the details page maps it).</summary>
    public static IReadOnlyDictionary<string, double> Hourly(Domain.Settings.Prices? stored)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        void Add(string type, double? value)
        {
            if (value is { } number)
            {
                result[type] = number;
            }
        }

        Add(TaskTypes.Automation, stored?.Automation);
        Add(TaskTypes.Consultancy, stored?.Consultancy);
        Add(TaskTypes.Development, stored?.Development);
        Add(TaskTypes.Machining, stored?.Machining);
        Add(TaskTypes.Assembly, stored?.Assembly);
        return result;
    }

    private static JsValue Of(Stored<double> value) => value.HasValue ? JsValue.Of(value.Value) : value.IsNull ? JsValue.Null : JsValue.Undefined;
}
