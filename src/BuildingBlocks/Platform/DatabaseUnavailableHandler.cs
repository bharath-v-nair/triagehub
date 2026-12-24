using System.Globalization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Answers 503 "try again" when the database connection is lost, with one warning in the log, so a 500 with its stack trace
/// always means a fault of the program. A save may be sent again safely: its idempotency key makes a second one harmless,
/// also when the connection broke during the commit and nobody knows whether the first one was stored.
/// </summary>
internal sealed partial class DatabaseUnavailableHandler(ILogger<DatabaseUnavailableHandler> logger) : IExceptionHandler
{
    // A database that restarts is back in about a second (docs/incidents/2026-12-24-database-restart.md).
    private const int RetryAfterSeconds = 2;

    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (!DatabaseUnavailableException.Caused(exception))
        {
            return false;
        }

        // Type and code only: a database message can quote a value.
        var root = exception.GetBaseException();
        LogUnavailable(logger, root.GetType().Name, (root as PostgresException)?.SqlState);
        context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        await Problems.WriteAsync(context, StatusCodes.Status503ServiceUnavailable, "database_unavailable", "The database does not answer. Try again.");
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request answered 503: no database connection ({ExceptionType} {SqlState})")]
    private static partial void LogUnavailable(ILogger logger, string exceptionType, string? sqlState);
}
