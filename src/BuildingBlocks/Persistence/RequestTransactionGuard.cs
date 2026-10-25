using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TriageHub.BuildingBlocks.Persistence;

/// <summary>
/// Refuses any EF command that is not inside a transaction. A module context's connection is the request
/// connection, which holds only the request transaction, so no EF read or write can run outside it (ADR 0015 S7a).
/// </summary>
internal sealed class RequestTransactionGuard : DbCommandInterceptor
{
    public static readonly RequestTransactionGuard Instance = new();

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) =>
        Check(command, result);

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result) =>
        Check(command, result);

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result) =>
        Check(command, result);

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Check(command, result));

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Check(command, result));

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Check(command, result));

    private static T Check<T>(DbCommand command, T result) => command.Transaction is null
        ? throw new InvalidOperationException("A database command ran outside the request transaction.")
        : result;
}
