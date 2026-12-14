using Dib4t.E2E.Pages.Blazor;
using Microsoft.Playwright;
using MongoDB.Bson;

namespace Dib4t.E2E.Harness;

/// <summary>
/// Base class of every E2E test: shares the <see cref="E2EHarness"/> (started once per run) and disposes the
/// browser sessions after the test, when xUnit knows the result (traces of failed tests are kept).
/// </summary>
[Collection(E2ECollectionDefinition.Name)]
public abstract class E2ETest(E2EHarness harness) : IAsyncLifetime
{
    /// <summary>User of the anonymized production fixture with six menu roles (tools/legacy/dibbak.cs anonymize).</summary>
    protected const string FixtureUser = "utilizador02@dib4t.local";

    protected const string FixturePassword = E2EHarness.SeedPassword;

    private readonly List<BrowserSession> _sessions = [];

    protected E2EHarness Harness { get; } = harness;

    protected static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>A fresh browser context and page on the app (default viewport 1366×768).</summary>
    protected async Task<BrowserSession> OpenAsync(ViewportSize? viewport = null)
    {
        var session = await Harness.OpenSessionAsync(Harness.New, viewport);
        _sessions.Add(session);
        return session;
    }

    /// <summary>A fresh session signed in as <see cref="FixtureUser"/>, on the home page.</summary>
    protected async Task<BrowserSession> SignInAsync(ViewportSize? viewport = null)
    {
        var session = await OpenAsync(viewport);
        await new NewLoginPage(session.Page).GotoAsync();
        await new NewLoginPage(session.Page).LoginAsync(FixtureUser, FixturePassword);
        return session;
    }

    /// <summary>
    /// <paramref name="snapshot"/> without the documents a scenario changed or added (<paramref name="touched"/>: the
    /// collection and the document), to check that every other document is still exactly the seed's.
    /// </summary>
    protected static DbSnapshot Except(DbSnapshot snapshot, Func<string, BsonDocument, bool> touched) =>
        DbSnapshot.From(snapshot.Collections.ToDictionary(c => c.Key, c => c.Value.Where(d => !touched(c.Key, d))));

    public virtual ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public virtual async ValueTask DisposeAsync()
    {
        foreach (var session in _sessions)
        {
            await session.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }
}
