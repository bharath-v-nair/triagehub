using Npgsql;

namespace TriageHub.Modules.Ops.Internal;

/// <summary>Opens a connection to the live database and runs <c>select 1</c>.</summary>
internal sealed class LiveDatabaseProbe(string? connectionString) : IAsyncDisposable
{
    private readonly NpgsqlDataSource? _dataSource =
        string.IsNullOrWhiteSpace(connectionString) ? null : NpgsqlDataSource.Create(connectionString);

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
