using KspShipViewer.Api.Rendering;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.Configure<BlenderOptions>(builder.Configuration.GetSection(BlenderOptions.SectionName));
builder.Services.AddSingleton<IVesselRenderer, BlenderVesselRenderer>();

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }))
    .WithTags("System");

app.MapVesselRenderEndpoints();

app.Run();

// Exposed so WebApplicationFactory-based integration tests can reference the entry point.
public partial class Program;
