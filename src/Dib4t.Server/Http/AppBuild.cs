using System.Reflection;
using System.Security.Cryptography;
using Dib4t.SharedKernel;

namespace Dib4t.Server.Http;

/// <summary>
/// The id of this build, so open pages notice a deploy without a hard refresh (<see cref="AppBuildTexts"/>). Taken
/// from the module version ids of the server, the WebAssembly client and the assemblies they share: builds are
/// deterministic, so the id changes when the code changes, and only then.
/// </summary>
public static class AppBuild
{
    public static string Id { get; } = Compute(
        typeof(AppBuild).Assembly,
        typeof(Dib4t.Client.Routes).Assembly,
        Dib4t.Contracts.ContractsAssembly.Assembly,
        SharedKernelAssembly.Assembly);

    public static string Compute(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var ids = assemblies.SelectMany(assembly => assembly.ManifestModule.ModuleVersionId.ToByteArray()).ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(ids))[..16];
    }

    /// <summary>
    /// Every response carries <see cref="AppBuildTexts.Header"/>. The host page (HTML) is sent with
    /// <c>Cache-Control: no-cache</c>, so a normal reload always gets the page of the running build; the files it links
    /// are fingerprinted (<c>MapStaticAssets</c>), so the new page never runs with old scripts or styles.
    /// </summary>
    public static IApplicationBuilder UseDib4tBuildHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        var response = context.Response;
        response.OnStarting(() =>
        {
            response.Headers[AppBuildTexts.Header] = Id;
            if (response.Headers.CacheControl.Count == 0
                && response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
            {
                response.Headers.CacheControl = "no-cache";
            }

            return Task.CompletedTask;
        });
        return next(context);
    });
}
