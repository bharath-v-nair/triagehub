using Microsoft.Extensions.Configuration;
using Npgsql;

namespace TriageHub.BuildingBlocks.Persistence;

/// <summary>
/// The pooled data sources (LLD §6): <c>Live</c> connects as the app role for site-scoped requests,
/// <c>System</c> as the system role for pre-scope lookups and background jobs.
/// Each pool is capped by <c>Database__MaxPoolSize</c>; each is created on first use.
/// </summary>
public sealed class DatabaseConnections(IConfiguration configuration) : IAsyncDisposable
{
    public const int DefaultMaxPoolSize = 20;

    private readonly Lazy<NpgsqlDataSource> _live = new(() => Create(configuration, "Live"));
    private readonly Lazy<NpgsqlDataSource> _system = new(() => Create(configuration, "System"));

    public NpgsqlDataSource Live => _live.Value;

    public NpgsqlDataSource System => _system.Value;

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
