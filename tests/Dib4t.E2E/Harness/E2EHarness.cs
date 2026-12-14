using Microsoft.Playwright;

namespace Dib4t.E2E.Harness;

/// <summary>
/// PLAN.md §11.7: starts the new app (mongo:9.0.8) once per test run, loads the seed backup into its database, and
/// shares one browser. Use it through <see cref="E2ETest"/>. The scenarios test the new app on its own; they are not
/// compared with the legacy app, from which the new app keeps moving away.
/// </summary>
public sealed class E2EHarness : IAsyncLifetime
{
    private IPlaywright? _playwright;
    private bool _disposed;

    /// <summary>The password of every user of the seed backup (<c>tools/legacy/dibbak.cs</c> anonymize).</summary>
    public const string SeedPassword = "dib4t-dev";

    public HarnessOptions Options { get; } = HarnessOptions.FromEnvironment();

    public NewApp New { get; private set; } = null!;

    public IBrowser Browser { get; private set; } = null!;

    /// <summary>For browsers the harness does not own, e.g. a persistent profile that is closed and reopened.</summary>
    public IPlaywright Playwright => _playwright ?? throw new InvalidOperationException("not started");

    /// <summary>The seed backup as loaded into the app (the expected database content after setup).</summary>
    public DibbakFile Seed { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Seed = DibbakFile.Read(Options.SeedBackup);
        New = new NewApp();

        try
        {
            // The container dominates the start-up time: start the app and Playwright in parallel.
            var playwright = Microsoft.Playwright.Playwright.CreateAsync();
            await Task.WhenAll(New.StartAsync(cancellationToken), playwright);
            _playwright = await playwright;
            Browser = await _playwright.Chromium.LaunchAsync(new() { Headless = !Options.Headed });

            await LoadSeedAsync(cancellationToken);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Puts the database back to the seed backup (for scenarios that need untouched data), once any restore still
    /// running on the server (one a failed scenario left behind) has ended.
    /// </summary>
    public async Task LoadSeedAsync(CancellationToken cancellationToken)
    {
        for (var i = 0; i < 600 && await New.RestoreStatusAsync(cancellationToken) is { Running: true }; i++)
        {
            await Task.Delay(500, cancellationToken);
        }

        await New.RestoreAsync(Options.SeedBackup, cancellationToken);
    }

    internal Task<BrowserSession> OpenSessionAsync(IAppUnderTest app, ViewportSize? viewport) =>
        BrowserSession.OpenAsync(Browser, app, Options.ArtifactsDirectory, viewport);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var errors = new List<Exception>();
        try
        {
            // The whole run's log store, before the app and its store go away (PLAN.md §3.3: "an integration test fails
            // if any of these appears in the log store after a full E2E run").
            IReadOnlyList<string> secrets = New is null ? [] : await New.SecretsInLogStoreAsync([SeedPassword], CancellationToken.None);
            if (secrets.Count > 0)
            {
                errors.Add(new InvalidOperationException(
                    $"secrets in the new app's log store after the run ({secrets.Count}):{Environment.NewLine}" + string.Join(Environment.NewLine, secrets.Take(20))));
            }
        }
#pragma warning disable CA1031 // a failed scan is reported, the app is still stopped
        catch (Exception ex)
#pragma warning restore CA1031
        {
            errors.Add(ex);
        }

        if (Browser is not null)
        {
            await Browser.DisposeAsync();
        }

        _playwright?.Dispose();
        try
        {
            if (New is not null)
            {
                await New.DisposeAsync();
            }
        }
#pragma warning disable CA1031 // reported together with the end checks' errors
        catch (Exception ex)
#pragma warning restore CA1031
        {
            errors.Add(ex);
        }

        if (errors.Count > 0)
        {
            throw new AggregateException("the E2E run's end checks or stopping the app failed", errors);
        }
    }
}

[CollectionDefinition(Name)]
public sealed class E2ECollectionDefinition : ICollectionFixture<E2EHarness>
{
    public const string Name = "E2E";
}
