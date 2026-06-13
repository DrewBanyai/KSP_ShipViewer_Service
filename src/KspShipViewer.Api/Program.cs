using KspShipViewer.Api.Hosting;
using KspShipViewer.Api.Rendering;
using KspShipViewer.Api.Rendering.Caching;
using KspShipViewer.Api.Rendering.Jobs;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var blenderSection = builder.Configuration.GetSection(BlenderOptions.SectionName);
builder.Services.Configure<BlenderOptions>(blenderSection);

if (blenderSection.GetValue("Mode", WorkerMode.Pool) == WorkerMode.Pool)
{
    // The pool is the execution strategy, a hosted service warming workers at startup, and the
    // readiness source (it knows when a warm worker has finished initializing).
    builder.Services.AddSingleton<BlenderWorkerPool>();
    builder.Services.AddSingleton<IBlenderExecutor>(sp => sp.GetRequiredService<BlenderWorkerPool>());
    builder.Services.AddSingleton<IRenderReadiness>(sp => sp.GetRequiredService<BlenderWorkerPool>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<BlenderWorkerPool>());
}
else
{
    builder.Services.AddSingleton<IBlenderExecutor, OneShotBlenderExecutor>();
    builder.Services.AddSingleton<IRenderReadiness, OneShotReadiness>();
}

builder.Services.AddSingleton<IVesselRenderer, BlenderVesselRenderer>();
builder.Services.AddSingleton<ICatalogIndex, CatalogIndex>();
builder.Services.AddSingleton<IResultCache, InMemoryResultCache>();
builder.Services.AddSingleton<IVesselRenderCache, VesselRenderCache>();
builder.Services.AddSingleton<IJobStore, InMemoryJobStore>();

// --- Production hardening (all config-driven, safe/off by default) ---------------------------
var hardening = ApiHardening.FromConfiguration(builder.Configuration);
hardening.AddServices(builder.Services);

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

hardening.UseMiddleware(app);

// Liveness: the process is up and serving. Always 200 once the host is running.
app.MapGet("/health", () => Results.Ok(new { status = "ok" }))
    .WithTags("System");

// Readiness: the renderer is configured and (pool mode) a warm worker has finished initializing.
app.MapGet("/health/ready", (IRenderReadiness readiness) =>
    {
        var payload = new { ready = readiness.IsReady, configured = readiness.IsConfigured, detail = readiness.Detail };
        return readiness.IsReady ? Results.Ok(payload) : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
    })
    .WithTags("System");

app.MapVesselRenderEndpoints(hardening.RateLimiterPolicyName);

app.Run();

// Exposed so WebApplicationFactory-based integration tests can reference the entry point.
public partial class Program;
