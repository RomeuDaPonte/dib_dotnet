using Microsoft.JSInterop;

namespace Dib4t.Client.Api;

/// <summary>
/// Notices a deploy while the page is open, so nobody needs a hard refresh (<see cref="SharedKernel.AppBuildTexts"/>).
/// The page knows the build it was loaded from (<c>&lt;meta name="dib4t-build"&gt;</c>, read by <c>wwwroot/js/build.js</c>);
/// every API answer says the server's (<see cref="BuildCheckHandler"/>). When they differ, a new version is
/// <see cref="IsAvailable"/> and <see cref="Available"/> is raised once (<c>AppUpdateNotice</c> then reloads the page).
/// </summary>
public sealed class AppUpdate(IJSRuntime js)
{
    public const string Module = "./js/build.js";

    private Task<string?>? _loadedBuild;

    /// <summary>Raised once, the first time an answer comes from a build other than the page's.</summary>
    public event Action? Available;

    /// <summary>The server runs a build other than the one this page was loaded from.</summary>
    public bool IsAvailable { get; private set; }

    /// <summary>Compares the build id of a server answer (<c>null</c>: none) with the page's.</summary>
    public async Task ObserveAsync(string? serverBuild)
    {
        if (IsAvailable || string.IsNullOrEmpty(serverBuild))
        {
            return;
        }

        var loaded = await (_loadedBuild ??= ReadLoadedBuildAsync());
        if (IsAvailable || string.IsNullOrEmpty(loaded) || string.Equals(loaded, serverBuild, StringComparison.Ordinal))
        {
            return;
        }

        IsAvailable = true;
        Available?.Invoke();
    }

    private async Task<string?> ReadLoadedBuildAsync()
    {
        try
        {
            await using var module = await js.InvokeAsync<IJSObjectReference>("import", Module);
            return await module.InvokeAsync<string?>("loadedBuild");
        }
        catch (JSException)
        {
            return null; // no build id: never offer an update rather than reload in a loop
        }
    }
}
