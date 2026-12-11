using TriageHub.Api;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity;
using TriageHub.Modules.Ops;

var builder = WebApplication.CreateBuilder(args);

builder.AddTelemetry();
builder.Services.AddPersistence(builder.Configuration).AddPlatform(builder.Configuration);
builder.Services.AddModules(builder.Configuration).AddLiveHub();

var app = builder.Build();

app.UseRequestStats();
app.UsePlatformErrors();
app.UseTraceparentResponseHeader();
app.UseForwardedHeaders();
app.UseRouting();
app.UseCsrf();
app.UseDemoInputGuard();
app.UseIpRateLimit();
app.UseRequestTransaction();
app.UseSessions();
app.UseIdempotency();
app.MapModules();

app.Run();

/// <summary>Entry point; public so integration tests can host it.</summary>
public partial class Program;
