using TriageHub.Api;

var builder = WebApplication.CreateBuilder(args);

builder.AddTelemetry();
builder.Services.AddModules(builder.Configuration);

var app = builder.Build();

app.UseTraceparentResponseHeader();
app.MapModules();

app.Run();

/// <summary>Entry point; public so integration tests can host it.</summary>
public partial class Program;
