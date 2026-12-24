using System.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Research.Internal;

/// <summary>Who does the research data work (ADR 0033): the central data analyst and biostatistician.</summary>
internal static class ResearchAccess
{
    public static bool IsResearcher(this RequestSession session) => session.IsCentral && (session.InRole("Analyst") || session.InRole("Biostatistician"));

    /// <summary>The refusal for a person who is not a researcher, or on a server without the read-only role's connection; else null.</summary>
    public static IResult? Refusal(this RequestSession session, DatabaseConnections connections) =>
        !session.IsResearcher() ? Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Research data is for the data analyst and the biostatistician")
        : !connections.HasAnalyst ? Problems.Result(StatusCodes.Status503ServiceUnavailable, "not_available", "Research data is not available on this server. The rest of TriageHub works as usual.")
        : null;

    /// <summary>One read of the copy; see <see cref="ReadCopyAsync{T}(DatabaseConnections, Func{CopySnapshot, Task{T}}, CancellationToken)"/>.</summary>
    public static Task<List<T>> ReadCopyAsync<T>(this DatabaseConnections connections, string sql, Func<NpgsqlDataReader, T> row, CancellationToken cancel,
        params object[] values) => connections.ReadCopyAsync(copy => copy.RowsAsync(sql, row, cancel, values), cancel);

    /// <summary>
    /// One write (or one look-up with the pseudonym key) as the system role, in its own transaction, with this person as the audit
    /// actor. The all-sites scope is read only (ADR 0006); the caller has checked the role first.
    /// </summary>
    public static async Task<T> SystemWriteAsync<T>(this IServiceScopeFactory scopes, RequestActor person, Func<RequestTransaction, AuditWriter, Task<T>> work, CancellationToken cancel)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancel);
        scope.ServiceProvider.GetRequiredService<RequestActor>().Set(person.StaffId!.Value, person.Role ?? "", person.DeviceId);
        var result = await work(transaction, scope.ServiceProvider.GetRequiredService<AuditWriter>());
        await transaction.CommitAsync(cancel);
        return result;
    }

    /// <summary>
    /// Reads of the copy as the read-only role of ADR 0032, for all sites. That role has no right to a name or a clinical
    /// table under this scope, so a mistake in a query cannot show one. All reads see one state of the copy, also when a refresh
    /// commits between them.
    /// </summary>
    public static async Task<T> ReadCopyAsync<T>(this DatabaseConnections connections, Func<CopySnapshot, Task<T>> read, CancellationToken cancel)
    {
        await using var connection = await DatabaseConnections.OpenAsync(connections.Analyst, cancel);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancel);
        await using (var scope = new NpgsqlCommand("select set_config('app.scope', 'all', true)", connection, transaction))
        {
            await scope.ExecuteNonQueryAsync(cancel);
        }

        return await read(new CopySnapshot(connection, transaction));
    }
}

/// <summary>One state of the reporting copy, open for several reads.</summary>
internal sealed class CopySnapshot(NpgsqlConnection connection, NpgsqlTransaction transaction)
{
    private const int LongSeconds = 100;
    private int? _seconds;

    /// <summary>For the reads of a freeze: a whole trial takes longer than the few seconds a screen may use.</summary>
    public async Task AllowLongReadsAsync(CancellationToken cancel)
    {
        _seconds = LongSeconds;
        await using var command = new NpgsqlCommand($"set local statement_timeout = '{LongSeconds}s'", connection, transaction);
        await command.ExecuteNonQueryAsync(cancel);
    }

    public async Task<List<T>> RowsAsync<T>(string sql, Func<NpgsqlDataReader, T> row, CancellationToken cancel, params object[] values)
    {
        var rows = new List<T>();
        await EachAsync(sql, r => rows.Add(row(r)), cancel, values);
        return rows;
    }

    /// <summary>One row at a time, for a read too large to keep.</summary>
    public async Task EachAsync(string sql, Action<NpgsqlDataReader> row, CancellationToken cancel, params object[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.CommandTimeout = _seconds ?? command.CommandTimeout;
        foreach (var value in values)
        {
            command.Parameters.Add(value as NpgsqlParameter ?? new NpgsqlParameter { Value = value });
        }

        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            row(reader);
        }
    }
}

/// <summary>The reporting copy's state (when, how many rows per site) and the refresh on demand.</summary>
internal static class CopyEndpoints
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DemoPause = TimeSpan.FromMinutes(10);

    internal sealed record SiteRows(Guid SiteId, long Rows, DateOnly FirstDay, DateOnly LastDay);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/research/copy", StateAsync);
        api.MapPost("/research/copy/refresh", RefreshAsync).AllowWithoutIdempotencyKey();
    }

    private static async Task<IResult> StateAsync(RequestSession session, ReportingCopy copy, DatabaseConnections connections, CancellationToken cancel) =>
        session.Refusal(connections) ?? TypedResults.Ok(await DescribeAsync(copy, connections, cancel));

    private static async Task<IResult> RefreshAsync(RequestSession session, RequestActor actor, ReportingCopy copy, DatabaseConnections connections,
        IConfiguration configuration, TimeProvider time, CancellationToken cancel)
    {
        if (session.Refusal(connections) is { } refusal)
        {
            return refusal;
        }

        // The open demo (ADR 0028) runs on a very small server, and a refresh writes the whole copy again.
        if (configuration.GetValue("Demo:Enabled", false) && await copy.LastAsync(cancel) is { } last && time.GetUtcNow() - last.FinishedAt < DemoPause)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "demo_limit", $"This demo refreshes the study data at most every {DemoPause.TotalMinutes:0} minutes.");
        }

        // Most refreshes finish while the person waits. A longer one goes on, and the screen reads the state until it is done.
        var refresh = copy.StartAsync(actor);
        if (await Task.WhenAny(refresh, Task.Delay(Wait, cancel)) != refresh)
        {
            cancel.ThrowIfCancellationRequested();
            return TypedResults.Accepted("/api/v1/research/copy", await DescribeAsync(copy, connections, cancel));
        }

        await refresh;
        return TypedResults.Ok(await DescribeAsync(copy, connections, cancel));
    }

    private static async Task<object> DescribeAsync(ReportingCopy copy, DatabaseConnections connections, CancellationToken cancel)
    {
        var last = await copy.LastAsync(cancel);
        var sites = await connections.ReadCopyAsync(
            "select site_id, count(*), min(day), max(day) from analytics.research_visit group by site_id order by site_id",
            r => new SiteRows(r.GetGuid(0), r.GetInt64(1), r.GetFieldValue<DateOnly>(2), r.GetFieldValue<DateOnly>(3)), cancel);
        return new { refreshedAt = last?.FinishedAt, reason = last?.Reason, rows = last?.Rows ?? 0, refreshing = copy.Refreshing, sites };
    }
}
