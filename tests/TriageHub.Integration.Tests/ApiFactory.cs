using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TriageHub.Integration.Tests;

/// <summary>Runs the real host in memory against the given live (app role) and system databases.</summary>
internal sealed class ApiFactory(string liveConnectionString, string systemConnectionString = "") : WebApplicationFactory<Program>
{
    /// <summary>Nothing listens on port 1, so connections are refused at once.</summary>
    public const string UnreachableDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=2";

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder
        .UseSetting("ConnectionStrings:Live", liveConnectionString)
        .UseSetting("ConnectionStrings:System", systemConnectionString)
        .UseSetting("Outbox:Enabled", "false")
        .UseSetting("Logging:LogLevel:Default", "Error");
}
