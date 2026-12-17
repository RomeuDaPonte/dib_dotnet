using Dib4t.SharedKernel;

namespace Dib4t.Client.Api;

/// <summary>Hands the server's build id of every API answer (<see cref="AppBuildTexts.Header"/>) to <see cref="AppUpdate"/>.</summary>
public sealed class BuildCheckHandler(AppUpdate update) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (response.Headers.TryGetValues(AppBuildTexts.Header, out var values))
        {
            await update.ObserveAsync(values.FirstOrDefault());
        }

        return response;
    }
}
