using Npgsql;

namespace TriageHub.Modules.Ops.Internal;

/// <summary>
/// Opens a connection to the live database and runs <c>select 1</c>. It has its own pool of one connection with
/// short timeouts, so readiness calls under load wait briefly and fail, rather than holding request connections.
/// </summary>
internal sealed class LiveDatabaseProbe : IAsyncDisposable
{
    public const string ApplicationName = "triagehub-ready";
    private const int TimeoutSeconds = 2;

    private readonly NpgsqlDataSource? _dataSource;

    public LiveDatabaseProbe(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        var builder = new NpgsqlDataSourceBuilder(connectionString);
        builder.ConnectionStringBuilder.MaxPoolSize = 1;
        builder.ConnectionStringBuilder.Timeout = TimeoutSeconds;
        builder.ConnectionStringBuilder.CommandTimeout = TimeoutSeconds;
        builder.ConnectionStringBuilder.ApplicationName = ApplicationName;
        _dataSource = builder.Build();
    }

    public bool IsConfigured => _dataSource is not null;

    public async Task PingAsync(CancellationToken cancellationToken)
    {
        if (_dataSource is null)
        {
            throw new InvalidOperationException("ConnectionStrings__Live is not set.");
        }

        await using var command = _dataSource.CreateCommand("select 1");
        await command.ExecuteScalarAsync(cancellationToken);
    }

    public ValueTask DisposeAsync() => _dataSource?.DisposeAsync() ?? ValueTask.CompletedTask;
}
