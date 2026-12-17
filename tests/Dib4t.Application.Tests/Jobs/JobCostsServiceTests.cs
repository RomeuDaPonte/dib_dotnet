using Dib4t.Application.Budgets;
using Dib4t.Application.Jobs;
using Dib4t.Application.Settings;
using Dib4t.Domain.Budgets;
using Dib4t.Domain.Entities;
using Dib4t.Domain.Jobs;
using Dib4t.Domain.Settings;
using Dib4t.SharedKernel;
using Dib4t.SharedKernel.Calculations;
using Dib4t.SharedKernel.Vocabulary;
using NSubstitute;

namespace Dib4t.Application.Tests.Jobs;

/// <summary><c>GET getForInvoicingCosts</c>: the jobs in "Para faturação" with their value and the details page's registered cost.</summary>
public sealed class JobCostsServiceTests
{
    private static readonly Stored<double> Zero = Stored<double>.Of(0);

    private readonly IJobRepository _jobs = Substitute.For<IJobRepository>();
    private readonly IBudgetTaskRepository _tasks = Substitute.For<IBudgetTaskRepository>();
    private readonly IPricesRepository _prices = Substitute.For<IPricesRepository>();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private JobCostsService Service => new(_jobs, _tasks, _prices);

    [Fact]
    public async Task Each_job_for_invoicing_has_its_value_and_the_registered_cost_of_the_details_page_by_budget_number()
    {
        var prices = new Prices(30, 40, 25, 35, 20, 30);
        _prices.FindAsync(Arg.Any<CancellationToken>()).Returns(prices);
        var withHours = Job("j1", "b1", 5000, dev: 10, machining: 4, assembly: 6, components: 300, automation: 120, materials: 50, others: 15, nonQuality: 7);
        var withoutTasks = Job("j2", "b2", 800, dev: 3, machining: 0, assembly: 0, components: 100, automation: 0, materials: 0, others: 0, nonQuality: 0);
        _jobs.ListAsync(Arg.Any<JobFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(
        [
            Populated(withoutTasks, "26-0009", "Cortiças Reunidas"),
            Populated(withHours, "26-0002", " Metalúrgica do Ave "),
        ]);
        BudgetTask[] tasks =
        [
            new("t1", "b1", TaskTypes.Development, "", 25, 8, 0),
            new("t2", "b1", TaskTypes.Machining, "", 40, 5, 0),
            new("t3", "b1", TaskTypes.Components, "", 1, 250, 0),
        ];
        _tasks.ListByBudgetAsync("b1", Arg.Any<CancellationToken>()).Returns(tasks);
        _tasks.ListByBudgetAsync("b2", Arg.Any<CancellationToken>()).Returns([]);

        var points = await Service.ListForInvoicingAsync(Cancellation);

        points.Select(p => (p.JobId, p.BudgetNumber, p.ClientName, p.FinalPrice)).Should().Equal(
            ("j1", "26-0002", "Metalúrgica do Ave", 5000d), ("j2", "26-0009", "Cortiças Reunidas", 800d));
        // the same amount the details page prints in its wrench box
        var costTasks = tasks.Select(t => new CostTask(t.TaskType, t.Quantity!.Value, t.UnitPrice!.Value)).ToList();
        var page = JobCostCalculations.Page(costTasks, JobCostsService.Values(withHours), 1, JobCostsService.Hourly(prices));
        JobCostCalculations.Euros(points[0].Registered!.Value).Should().Be(page.Summary.Registered);
        points[0].Registered.Should().BeGreaterThan(0);
        points[1].Registered.Should().Be(0, "a budget without tasks registers nothing on the details page");
        await _jobs.Received(1).ListAsync(Arg.Is<JobFilter>(f => f.States!.SequenceEqual(new[] { JobStates.ForInvoicing }) && f.Excluded == null),
            Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_cost_that_is_not_a_number_is_null()
    {
        _prices.FindAsync(Arg.Any<CancellationToken>()).Returns((Prices?)null);
        var job = Job("j1", "b1", 100, dev: 2, machining: 0, assembly: 0, components: 0, automation: 0, materials: 0, others: 0, nonQuality: 0) with
        {
            Others = Stored<double>.Missing,
        };
        _jobs.ListAsync(Arg.Any<JobFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([Populated(job, "26-0001", "X")]);
        _tasks.ListByBudgetAsync("b1", Arg.Any<CancellationToken>()).Returns([new BudgetTask("t1", "b1", TaskTypes.Automation, "", 10, 1, 0)]);

        var points = await Service.ListForInvoicingAsync(Cancellation);

        points.Should().ContainSingle().Which.Registered.Should().BeNull();
    }

    private static Job Job(string id, string budgetId, double finalPrice, double dev, double machining, double assembly, double components,
        double automation, double materials, double others, double nonQuality) =>
        new(id, Zero, finalPrice, JobStates.ForInvoicing, "x", Stored<bool>.Of(false), Stored<double>.Of(components), Stored<double>.Of(automation),
            Stored<double>.Of(materials), Stored<double>.Of(others), Stored<double>.Of(nonQuality), [], budgetId, "Ana", null, null,
            new JobHours(Stored<double>.Of(dev), 0, 0, "a"),
            new JobMachiningStatistic(new JobHours(Stored<double>.Of(machining), 0, 0, "b"), "n/a", "n/a", "n/a", null),
            new JobAssemblyStatistic(new JobHours(Stored<double>.Of(assembly), 0, 0, "c"), "n/a", "n/a", "n/a", "n/a", "n/a", "n/a", "1", null), "Média", 0);

    private static PopulatedJob Populated(Job job, string budgetNumber, string clientName) =>
        new(job, new BudgetDetails(
            new Budget(job.BudgetId!, 0, true, true, 35, 60, 30, true, "c1", "Máquina", "Eng.ª Maria", "u1", budgetNumber, "30 dias", 1000, "", null, 0),
            new BusinessEntity("c1", clientName, null, null, null, null, null, "Cliente", 0), null), JobPopulation.BudgetAndClient);
}
