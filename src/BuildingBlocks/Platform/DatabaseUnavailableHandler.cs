using System.Globalization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Answers 503 "try again" when the database connection is lost, with one warning in the log, so a 500 with its stack trace
/// is something to fix: the program, a slow query, a lock or a setting. A save with an idempotency key may be sent again safely,
/// also when the connection broke during the commit and nobody knows whether the first one was stored. A write without a key
/// relies on its own check for duplicates, and may then answer 409 for something that was stored.
/// </summary>
internal sealed partial class DatabaseUnavailableHandler(ILogger<DatabaseUnavailableHandler> logger) : IExceptionHandler
{
    // A database that restarts is back in about a second (docs/incidents/2026-12-24-database-restart.md).
    private const int RetryAfterSeconds = 2;

    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        // When the server named a fault, that decides. Otherwise a broken connection does: a server that falls silent shows as a
        // timeout, like a slow query, but Npgsql then gives up the connection because its cancel request got no answer either.
        var root = exception.GetBaseException();
        if (!DatabaseUnavailableException.Caused(exception)
            && (root is PostgresException || context.RequestServices.GetService<RequestTransaction>()?.IsBroken is not true))
        {
            return false;
        }

        // A code only: a database message can quote a value.
        LogUnavailable(logger, (exception as DatabaseUnavailableException)?.Reason ?? (root as PostgresException)?.SqlState ?? "connection_lost");
        context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        await Problems.WriteAsync(context, StatusCodes.Status503ServiceUnavailable, "database_unavailable", "The database does not answer. Try again.");
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request answered 503: no database connection ({Reason})")]
    private static partial void LogUnavailable(ILogger logger, string reason);
}
