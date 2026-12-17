using Dib4t.Application;
using Dib4t.Infrastructure;
using Dib4t.Server.Auth;
using Dib4t.Server.Components;
using Dib4t.Server.Http;
using Dib4t.Server.Logging;
using Microsoft.AspNetCore.Diagnostics;

// The container's health check (PLAN.md §12): the image has no curl, so the app asks its own /health and exits.
if (args is [HealthEndpoint.ProbeArgument])
{
    return await HealthEndpoint.RunProbeAsync();
}

var builder = WebApplication.CreateBuilder(args);

// Security review (PLAN.md §10 Phase 6): no request body over 1 MB (Kestrel's default is 30 MB). JSON bodies stop at
// 100 kB anyway (LegacyJsonBody); only the restore upload raises its own limit ([RequestSizeLimit], 1 GiB).
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = LegacyJsonBody.MaxRequestBodyBytes);

builder.Services.AddApplication();
builder.Services.AddOptions<Dib4t.Application.Common.AppOptions>()
    .Bind(builder.Configuration.GetSection(Dib4t.Application.Common.AppOptions.SectionName))
    .Validate(options => options.FindTimeZone() is not null, "App:TimeZone is not a time zone this system knows (IANA id, e.g. Europe/Lisbon).")
    .ValidateOnStart();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddStartupSeeding();
builder.Services.AddScheduledBackup();
builder.Services.AddDib4tAuth(builder.Configuration);
builder.Services.AddDib4tHealthChecks();
builder.AddDib4tLogging();
builder.Services.AddExceptionHandler<LegacyExceptionHandler>();
builder.Services.AddControllers().AddJsonOptions(json =>
{
    // Like Express's JSON.stringify: non-ASCII text as is (not \u escapes), numbers as JavaScript writes them.
    json.JsonSerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
    json.JsonSerializerOptions.Converters.Add(new JsNumberJsonConverter());
    json.JsonSerializerOptions.Converters.Add(new JsDateJsonConverter());
});
builder.Services.AddRazorComponents()
    .AddInteractiveWebAssemblyComponents();

var app = builder.Build();
app.LogLifetime();

// Build id on every response, no-cache on the host page: open pages pick up a deploy without a hard refresh.
app.UseDib4tBuildHeaders();

// Request id + one log entry per API request first, so they cover the error responses below (PLAN.md §3.3).
app.UseDib4tRequestLogging();
app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandler = LegacyExceptionHandler.WriteFallbackAsync });

// Unknown client routes re-execute to the client's "not found" page; API routes keep their own (legacy) responses.
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.Use((context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api")
        && context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
    {
        statusCodePages.Enabled = false;
    }

    return next(context);
});

// The token is read only for [Authorize] endpoints (AuthSetup.ReadTokenHeader).
app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapDib4tHealth();
app.MapControllers();
app.MapRazorComponents<App>()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(Dib4t.Client.Routes).Assembly);

await app.RunAsync();
return 0;
