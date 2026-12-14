namespace Dib4t.E2E.Harness;

/// <summary>
/// The app the scenarios run against (PLAN.md §11.7): the new app on its own mongo:9.0.8, driven through the page
/// objects in <c>Pages/Blazor</c>.
/// </summary>
public interface IAppUnderTest
{
    /// <summary>Used in messages and artifact names.</summary>
    string Name { get; }

    /// <summary>Origin of the UI, e.g. <c>http://localhost:3010</c>.</summary>
    Uri UiBaseUrl { get; }

    /// <summary>Base of the API, ending with <c>/api/</c>.</summary>
    Uri ApiBaseUrl { get; }

    /// <summary>Replaces the app's database with the content of a <c>.dibbak</c> backup.</summary>
    Task RestoreAsync(string backupPath, CancellationToken cancellationToken);

    /// <summary>Every document of the app's database, for the field-by-field and BSON-type checks.</summary>
    Task<DbSnapshot> SnapshotAsync(CancellationToken cancellationToken);
}
