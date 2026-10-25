using TriageHub.Api;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

var builder = WebApplication.CreateBuilder(args);

builder.AddTelemetry();
builder.Services.AddPersistence(builder.Configuration).AddPlatform(builder.Configuration);
builder.Services.AddModules(builder.Configuration);

var app = builder.Build();

app.UsePlatformErrors();
app.UseTraceparentResponseHeader();
app.UseRouting();
app.UseRequestTransaction();
app.UseIdempotency();
app.MapModules();

app.Run();

/// <summary>Entry point; public so integration tests can host it.</summary>
public partial class Program;
