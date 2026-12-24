using System.Net.Sockets;
using Npgsql;

namespace TriageHub.BuildingBlocks.Persistence;

/// <summary>No connection for a request in time: the database does not answer, or every pooled connection is busy.</summary>
public sealed class DatabaseUnavailableException(string reason, Exception inner) : Exception("No database connection in time.", inner)
{
    /// <summary>All connections of this instance are in use: slow queries or a leak, not a database that is down.</summary>
    public const string PoolExhausted = "pool_exhausted";

    public const string ConnectTimeout = "connect_timeout";

    public string Reason => reason;

    /// <summary>
    /// True when the fault, or one it wraps, is a lost or refused database connection, so the same request can work a moment
    /// later. Not a slow query, a lock, a transaction left open or a wrong password: those need a person to fix something.
    /// </summary>
    public static bool Caused(Exception? fault)
    {
        for (; fault is not null; fault = fault.InnerException)
        {
            switch (fault)
            {
                case DatabaseUnavailableException:
                case NpgsqlException { InnerException: IOException or SocketException }:
                    return true;
                case PostgresException
                {
                    SqlState: PostgresErrorCodes.AdminShutdown or PostgresErrorCodes.CrashShutdown
                    or PostgresErrorCodes.CannotConnectNow or PostgresErrorCodes.TooManyConnections or PostgresErrorCodes.ConnectionException
                    or PostgresErrorCodes.ConnectionDoesNotExist or PostgresErrorCodes.ConnectionFailure
                }:
                    return true;
            }
        }

        return false;
    }
}
