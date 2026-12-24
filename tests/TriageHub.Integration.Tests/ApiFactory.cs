using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Runs the real host in memory against the given live (app role) and system databases. A test can set the clock,
/// add settings, and capture every log line (to check that nothing secret is logged).
/// </summary>
internal sealed class ApiFactory(
    string liveConnectionString, string systemConnectionString = "", TestClock? clock = null,
    IReadOnlyDictionary<string, string>? settings = null, LogCapture? logs = null, Action<IServiceCollection>? services = null,
    string analystConnectionString = "")
    : WebApplicationFactory<Program>
{
    /// <summary>Nothing listens on port 1, so connections are refused at once.</summary>
    public const string UnreachableDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=2";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder
            .UseSetting("ConnectionStrings:Live", liveConnectionString)
            .UseSetting("ConnectionStrings:System", systemConnectionString)
            .UseSetting("ConnectionStrings:Analyst", analystConnectionString)
            .UseSetting("Outbox:Enabled", "false")
            .UseSetting("RetriageChecker:Enabled", "false")
            .UseSetting("EhealthSender:Enabled", "false")
            .UseSetting("ResearchCopy:Enabled", "false")
            .UseSetting("Reports:Enabled", "false")
            .UseSetting("DailyTotals:Enabled", "false")
            .UseSetting("Safety:Enabled", "false")
            .UseSetting("AuditChain:Enabled", "false")
            .UseSetting("Logging:LogLevel:Default", logs is null ? "Error" : "Trace");
        foreach (var (name, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(name, value);
        }

        builder.ConfigureTestServices(collection =>
        {
            if (clock is not null)
            {
                collection.Replace<TimeProvider>(clock);
            }

            if (logs is not null)
            {
                collection.AddSingleton<ILoggerProvider>(logs);
            }

            services?.Invoke(collection);
        });
    }
}

/// <summary>Keeps every log message, with exception text, so a test can search it.</summary>
internal sealed class LogCapture : ILoggerProvider
{
    private readonly List<string> _lines = [];

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return [.. _lines];
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Capture(this);

    public void Dispose()
    {
    }

    private sealed class Capture(LogCapture owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner._lines)
            {
                owner._lines.Add(formatter(state, exception) + exception);
            }
        }
    }
}
