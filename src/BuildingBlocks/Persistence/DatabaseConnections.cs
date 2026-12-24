using Microsoft.Extensions.Configuration;
using Npgsql;

namespace TriageHub.BuildingBlocks.Persistence;

/// <summary>
/// The pooled data sources (LLD §6): <c>Live</c> connects as the app role for site-scoped requests,
/// <c>System</c> as the system role for pre-scope lookups and background jobs, <c>Analyst</c> as the read-only role
/// for the research copy and, unless <c>Pilot</c> names another database, the data assistant's approved queries (ADR 0032).
/// Each pool is capped by <c>Database__MaxPoolSize</c>; each is created on first use.
/// </summary>
public sealed class DatabaseConnections(IConfiguration configuration) : IAsyncDisposable
{
    public const int DefaultMaxPoolSize = 20;

    private readonly Lazy<NpgsqlDataSource> _live = new(() => Create(configuration, "Live"));
    private readonly Lazy<NpgsqlDataSource> _system = new(() => Create(configuration, "System"));
    private readonly Lazy<NpgsqlDataSource> _analyst = new(() => Create(configuration, "Analyst"));
    private readonly Lazy<NpgsqlDataSource> _pilot = new(() => Create(configuration, "Pilot"));

    public NpgsqlDataSource Live => _live.Value;

    public NpgsqlDataSource System => _system.Value;

    public NpgsqlDataSource Analyst => _analyst.Value;

    /// <summary>
    /// The analyst role in the database that holds the pilot. Pilot B stays out of a database with the trial's demo data
    /// (ADR 0030), so a server that shows both sets <c>ConnectionStrings__Pilot</c>; without it, it is <see cref="Analyst"/>.
    /// </summary>
    public NpgsqlDataSource Pilot => Has("Pilot") ? _pilot.Value : Analyst;

    public bool HasPilot => Has("Pilot") || HasAnalyst;

    /// <summary>
    /// False when <c>ConnectionStrings__Analyst</c> is missing. It serves optional features only, so they turn themselves
    /// off and the rest of the app runs; <c>Live</c> and <c>System</c> are core settings and have no such check.
    /// </summary>
    public bool HasAnalyst => Has("Analyst");

    private bool Has(string name) => !string.IsNullOrWhiteSpace(configuration.GetConnectionString(name));

    public async ValueTask DisposeAsync()
    {
        if (_live.IsValueCreated)
        {
            await _live.Value.DisposeAsync();
        }

        if (_system.IsValueCreated)
        {
            await _system.Value.DisposeAsync();
        }

        if (_analyst.IsValueCreated)
        {
            await _analyst.Value.DisposeAsync();
        }

        if (_pilot.IsValueCreated)
        {
            await _pilot.Value.DisposeAsync();
        }
    }

    private static NpgsqlDataSource Create(IConfiguration configuration, string name)
    {
        var connectionString = configuration.GetConnectionString(name);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"ConnectionStrings__{name} is not set.");
        }

        var builder = new NpgsqlDataSourceBuilder(connectionString);
        builder.ConnectionStringBuilder.MaxPoolSize = configuration.GetValue("Database:MaxPoolSize", DefaultMaxPoolSize);
        return builder.Build();
    }
}
