using System.Data;
using Npgsql;

namespace TriageHub.BuildingBlocks.Persistence;

/// <summary>
/// The one transaction on one connection that a request or a background job runs in (ADR 0015 B8, S7).
/// Every module DbContext and every raw SQL command in the DI scope shares it, reads included;
/// the site scope is set inside it with <c>SET LOCAL</c>, so a pooled connection never carries it to the next user.
/// </summary>
public sealed class RequestTransaction(DatabaseConnections connections) : IAsyncDisposable
{
    private NpgsqlConnection? _connection;
    private NpgsqlTransaction? _transaction;
    private bool _completed;
    private bool _released;

    public bool IsActive => _transaction is not null && !_completed;

    /// <summary>The connection broke while this transaction held it, for example because the server fell silent.</summary>
    public bool IsBroken => _connection?.FullState.HasFlag(ConnectionState.Broken) is true;

    /// <summary>The scope applied to this transaction, or null while every site-scoped table is closed.</summary>
    public SiteScope? Scope { get; private set; }

    public NpgsqlConnection Connection => _completed ? throw Over() : _connection ?? throw NotBegun();

    public NpgsqlTransaction Transaction => _completed ? throw Over() : _transaction ?? throw NotBegun();

    /// <summary>Begins on the live database as the app role, with no scope until <see cref="ApplyScopeAsync"/>.</summary>
    public Task BeginAsync(CancellationToken cancellationToken) => BeginAsync(connections.Live, cancellationToken);

    /// <summary>Begins on the system database as the system role, with the system scope, or a narrower one, applied.</summary>
    public async Task BeginSystemAsync(CancellationToken cancellationToken, SiteScope? scope = null)
    {
        await BeginAsync(connections.System, cancellationToken);
        await ApplyScopeAsync(scope ?? SiteScope.System, cancellationToken);
    }

    /// <summary>Sets <c>app.scope</c> and <c>app.site_id</c> for the rest of the transaction; once per transaction.</summary>
    public async Task ApplyScopeAsync(SiteScope scope, CancellationToken cancellationToken)
    {
        if (Scope is not null)
        {
            throw new InvalidOperationException("The site scope is set once per request transaction.");
        }

        await using var command = new NpgsqlCommand(
            "select set_config('app.scope', $1, true), set_config('app.site_id', $2, true)", Connection, Transaction)
        {
            Parameters = { new() { Value = scope.Kind }, new() { Value = scope.SiteId?.ToString() ?? "" } },
        };
        await command.ExecuteNonQueryAsync(cancellationToken);
        Scope = scope;
    }

    /// <summary>A command on the request connection, in the request transaction, with positional parameters ($1, $2, …).</summary>
    public NpgsqlCommand CreateCommand(string sql, params object?[] values)
    {
        var command = new NpgsqlCommand(sql, Connection, Transaction);
        foreach (var value in values)
        {
            command.Parameters.Add(value as NpgsqlParameter ?? new NpgsqlParameter { Value = value ?? DBNull.Value });
        }

        return command;
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (_released || _completed)
        {
            return;
        }

        await Transaction.CommitAsync(cancellationToken);
        _completed = true;
    }

    /// <summary>
    /// Commits and gives the connection back before a long wait that needs no database, such as a model call: an idle open
    /// transaction is ended by the server after 30 seconds, and it keeps a connection from everyone else. Nothing in this
    /// request can use the database afterwards.
    /// </summary>
    public async Task CommitAndReleaseAsync(CancellationToken cancellationToken)
    {
        await CommitAsync(cancellationToken);
        await DisposeAsync();
        _released = true;
    }

    /// <summary>Rolls back anything not committed and returns the connection to the pool.</summary>
    public async ValueTask DisposeAsync()
    {
        _completed = true;
        if (_transaction is not null)
        {
            await _transaction.DisposeAsync();
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    private async Task BeginAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        if (_connection is not null)
        {
            throw new InvalidOperationException("The request transaction has already begun.");
        }

        _connection = await DatabaseConnections.OpenAsync(dataSource, cancellationToken);
        _transaction = await _connection.BeginTransactionAsync(cancellationToken);
    }

    // SQL after the commit would run without the site scope and outside any transaction: it stops here instead.
    private static InvalidOperationException Over() => new("The request transaction is over: nothing can use the database after its commit.");

    private static InvalidOperationException NotBegun() =>
        new("No request transaction: begin the request transaction before using the database.");
}
