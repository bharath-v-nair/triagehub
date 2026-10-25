using TriageHub.Api;
using TriageHub.BuildingBlocks.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.AddTelemetry();
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddModules(builder.Configuration);

var app = builder.Build();

app.UseTraceparentResponseHeader();
app.UseRouting();
app.UseRequestTransaction();
app.MapModules();

app.Run();

/// <summary>Entry point; public so integration tests can host it.</summary>
public partial class Program;
