using Dib4t.Server.Auth;
using Dib4t.Server.Tests.Settings;
using Dib4t.SharedKernel.Auth;
using Dib4t.Tests.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Dib4t.Server.Tests;

/// <summary>
/// Security review (PLAN.md §10 Phase 6), "authz on every endpoint": every <c>/api</c> endpoint the app maps is in the
/// §6 auth table below with its column (A = anonymous, T = token, S = token + <c>canSeeDefinicoes</c>,
/// B = token + <c>canSeeOrcamentos</c>), and no other
/// endpoint exists; then every T and S endpoint is called without a token, with a token that is not valid, and every
/// S endpoint as a user without the settings role. A new endpoint fails here until it is added to the table.
/// </summary>
public sealed class ApiAuthorizationTests(AppWithMongo app) : IClassFixture<AppWithMongo>
{
    private const string AnyId = "0123456789abcdef01234567";

    /// <summary>PLAN.md §6, one row per method and route template.</summary>
    private static readonly Dictionary<string, char> Expected = new(StringComparer.Ordinal)
    {
        ["POST /api/account/login"] = 'A',
        ["GET /api/account/me"] = 'T',
        ["POST /api/account/create"] = 'S',
        ["GET /api/account/roles"] = 'S',
        ["GET /api/account/users"] = 'S',
        ["GET /api/account/{id}"] = 'S',
        ["PUT /api/account/{id}"] = 'S',
        ["DELETE /api/account/{id}"] = 'S',

        ["GET /api/budget"] = 'T',
        ["GET /api/budget/mine"] = 'B',
        ["GET /api/budget/search"] = 'T',
        ["GET /api/budget/getById/{budgetId}"] = 'T',
        ["GET /api/budget/revisions/{budgetNumber}"] = 'T',
        ["POST /api/budget"] = 'T',
        ["POST /api/budget/clone/{budgetId}"] = 'T',
        ["POST /api/budget/newrevision/{budgetId}"] = 'T',
        ["PUT /api/budget/{budgetId}"] = 'T',
        ["PUT /api/budget/patchProperty/{budgetId}"] = 'T',
        ["PUT /api/budget/import/{budgetId}"] = 'T',
        ["GET /api/budget/getPdf/{budgetId}"] = 'T',

        ["POST /api/task/createDefaultTask/{budgetId}"] = 'T',
        ["GET /api/task/getBudgetTasks/{budgetId}"] = 'T',
        ["GET /api/task/getTaskTypes"] = 'T',
        ["POST /api/task"] = 'T',
        ["PUT /api/task/{taskId}/{budgetId}"] = 'T',
        ["DELETE /api/task/{taskId}/{budgetId}"] = 'T',

        ["GET /api/entity/getAllPaymentConditions"] = 'T',
        ["GET /api/entity/getAll"] = 'T',
        ["GET /api/entity/getallclients"] = 'T',
        ["GET /api/entity/getentityTypes"] = 'T',
        ["POST /api/entity"] = 'T',
        ["PUT /api/entity/{id}"] = 'T',
        ["POST /api/entity/search"] = 'T',
        ["GET /api/entity/{id}"] = 'T',
        ["POST /api/entity/addPaymentMethod"] = 'T',
        ["PUT /api/entity/updatePaymentMethod/{paymentMethodId}"] = 'T',
        ["DELETE /api/entity/deletePaymentMethod/{paymentMethodId}"] = 'T',

        ["GET /api/prices"] = 'T',
        ["POST /api/prices"] = 'S',

        ["GET /api/printer-settings"] = 'S',
        ["GET /api/printer-settings/{templateName}"] = 'S',
        ["POST /api/printer-settings"] = 'S',
        ["PUT /api/printer-settings/{id}"] = 'S',
        ["DELETE /api/printer-settings/{id}"] = 'S',

        ["POST /api/job"] = 'T',
        ["POST /api/job/print/{budgetId}"] = 'T',
        ["PUT /api/job/statistics/{jobId}"] = 'T',
        ["PATCH /api/job/dueDate/{jobId}"] = 'T',
        ["PATCH /api/job/state/{jobId}"] = 'T',
        ["PATCH /api/job/changeJobPriority/{jobId}"] = 'T',
        ["PATCH /api/job/statisticsDates/{jobId}"] = 'T',
        ["PATCH /api/job/register/{jobId}"] = 'T',
        ["PATCH /api/job/singleProperty/{jobId}"] = 'T',
        ["PATCH /api/job/updateVerifications/{jobId}"] = 'T',
        ["GET /api/job/getById/{jobId}"] = 'T',
        ["GET /api/job/getCounts"] = 'T',
        ["GET /api/job/getValidTryOnFirstTestCountersByYear/{year}"] = 'T',
        ["GET /api/job/getMonthlyCountsByYear/{year:int}"] = 'T',
        ["GET /api/job/getClientCountsByYear/{year:int}"] = 'T',
        ["GET /api/job/getForInvoicingCosts"] = 'T',
        ["GET /api/job/getUnfinished"] = 'T',
        ["GET /api/job/getAll"] = 'T',
        ["GET /api/job/getByState/{state}"] = 'T',
        ["GET /api/job/getByBudgetNumber/{budgetNumber}"] = 'T',
        ["GET /api/job/getByBudgetId/{budgetId}"] = 'T',
        ["GET /api/job/{jobId}"] = 'T',

        ["GET /api/database/info"] = 'S',
        ["GET /api/database/backup"] = 'S',
        ["POST /api/database/restore"] = 'S',
        ["GET /api/database/restore/status"] = 'S',

        ["GET /api/logs"] = 'S',
        ["GET /api/logs/facets"] = 'S',
    };

    private readonly HttpClient _anonymous = app.Factory.CreateClient();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<string> Protected => [.. Expected.Where(e => e.Value != 'A').Select(e => e.Key)];

    public static TheoryData<string> SettingsOnly => [.. Expected.Where(e => e.Value == 'S').Select(e => e.Key)];

    public static TheoryData<string> BudgetsOnly => [.. Expected.Where(e => e.Value == 'B').Select(e => e.Key)];

    [Fact]
    public void Every_api_endpoint_has_the_auth_column_of_the_plan()
    {
        _ = app.Factory.Server; // starts the host
        var actual = app.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.TrimStart('/').StartsWith("api/", StringComparison.OrdinalIgnoreCase) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])
                .Select(method => (Key: $"{method} /{e.RoutePattern.RawText!.Trim('/')}", Auth: AuthColumn(e))))
            .ToDictionary(e => e.Key, e => e.Auth, StringComparer.Ordinal);

        actual.Should().BeEquivalentTo(Expected);
    }

    [Theory]
    [MemberData(nameof(Protected))]
    public async Task A_protected_endpoint_refuses_a_missing_or_invalid_token(string endpoint)
    {
        var (method, path) = Request(endpoint);

        var none = await ContractHttp.SendAsync(_anonymous, method, path, "{}", null, Cancellation);
        var invalid = await ContractHttp.SendAsync(_anonymous, method, path, "{}", "not-a-jwt", Cancellation);

        (none.Status, none.Text).Should().Be((401, AuthTexts.NoToken));
        (invalid.Status, invalid.Text).Should().Be((400, AuthTexts.InvalidToken));
    }

    [Theory]
    [MemberData(nameof(SettingsOnly))]
    public async Task A_settings_endpoint_refuses_a_user_without_canSeeDefinicoes(string endpoint)
    {
        var (method, path) = Request(endpoint);
        using var limited = app.CreateClient(TestUser.Limited);

        var answer = await ContractHttp.SendAsync(limited, method, path, "{}", null, Cancellation);

        (answer.Status, answer.Text).Should().Be((401, AuthTexts.NoPermission));
    }

    [Theory]
    [MemberData(nameof(BudgetsOnly))]
    public async Task A_budgets_endpoint_refuses_a_user_without_canSeeOrcamentos(string endpoint)
    {
        var (method, path) = Request(endpoint);
        using var limited = app.CreateClient(TestUser.Limited);

        var answer = await ContractHttp.SendAsync(limited, method, path, "{}", null, Cancellation);

        (answer.Status, answer.Text).Should().Be((401, AuthTexts.NoPermission));
    }

    /// <summary>A, T, S or B from the endpoint's metadata; <c>-</c> when it has no authorization at all.</summary>
    private static char AuthColumn(Endpoint endpoint)
    {
        if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return 'A';
        }

        var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
        return authorize.Count == 0 ? '-'
            : authorize.Any(a => a.Policy == Policies.CanSeeDefinicoes) ? 'S'
            : authorize.Any(a => a.Policy == Policies.CanSeeOrcamentos) ? 'B'
            : authorize.All(a => a.Policy is null && a.Roles is null) ? 'T'
            : '?';
    }

    /// <summary>The method and a concrete path: every route parameter is a valid ObjectId (an <c>int</c> one is a year).</summary>
    private static (HttpMethod Method, string Path) Request(string endpoint)
    {
        var space = endpoint.IndexOf(' ', StringComparison.Ordinal);
        var path = System.Text.RegularExpressions.Regex.Replace(endpoint[(space + 1)..], @"\{[^}]+:int\}", "2026");
        path = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]+\}", AnyId);
        return (new HttpMethod(endpoint[..space]), path);
    }
}
