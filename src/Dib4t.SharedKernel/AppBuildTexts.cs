namespace Dib4t.SharedKernel;

/// <summary>
/// How an open page learns that a new version was deployed (no hard refresh needed). The server writes its build id
/// into the host page (<see cref="MetaName"/>) and into every response (<see cref="Header"/>); the client compares
/// the two and reloads when they differ.
/// </summary>
public static class AppBuildTexts
{
    /// <summary>Response header with the running server's build id.</summary>
    public const string Header = "x-dib4t-build";

    /// <summary><c>&lt;meta name="…" content="build id"&gt;</c> in the host page: the build the page was loaded from.</summary>
    public const string MetaName = "dib4t-build";
}
