using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Npgsql;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Integration.Tests;

/// <summary>A lost database connection answers 503 with Retry-After ("try again"); a fault of the program stays a 500.</summary>
public class DatabaseLostTests(PostgresFixture postgres)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_connection_lost_during_a_save_answers_503_and_the_same_key_then_saves_once()
    {
        var database = await postgres.CreateDatabaseAsync("lost", migrateAndSeed: true);
        await using var host = await PlatformHost.StartAsync(database);
        var key = Guid.CreateVersion7();
        HttpRequestMessage Save() =>
            PlatformHost.Write(HttpMethod.Post, "/api/v1/slow-notes", key, Seed.Site1, new NoteBody("chest pain", "Synthetic Person"));

        var saving = host.Client.SendAsync(Save(), Cancel);
        const string OfTheApp = "from pg_stat_activity where datname = current_database() and usename = 'triagehub_app'";
        for (var i = 0; i < 100 && await Sql.ScalarAsync<long>(database.Superuser, $"select count(*) {OfTheApp} and state = 'idle in transaction'") == 0; i++)
        {
            await Task.Delay(50, Cancel);
        }

        Assert.True(await Sql.ScalarAsync<bool>(database.Superuser, $"select bool_and(pg_terminate_backend(pid)) {OfTheApp}"));
        host.Gate.SetResult();
        using var lost = await saving;

        await AssertTryAgainAsync(lost);
        Assert.Equal(0L, await Sql.CountAsync(database.Superuser, "test.note"));

        using var again = await host.Client.SendAsync(Save(), Cancel);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(1L, await Sql.CountAsync(database.Superuser, "test.note"));
    }

    [Fact]
    public async Task A_database_that_cannot_be_reached_answers_503()
    {
        await using var api = new ApiFactory(ApiFactory.UnreachableDatabase);

        using var response = await api.CreateClient().GetAsync("/api/v1/session", Cancel);

        await AssertTryAgainAsync(response);
    }

    public static TheoryData<string, bool> States => new()
    {
        { PostgresErrorCodes.AdminShutdown, true }, { PostgresErrorCodes.CrashShutdown, true }, { PostgresErrorCodes.CannotConnectNow, true },
        { PostgresErrorCodes.ConnectionFailure, true }, { PostgresErrorCodes.TooManyConnections, true },
        // Faults of the program or its settings: a query that ran too long, a transaction left open, a wrong password, a rule broken.
        { PostgresErrorCodes.QueryCanceled, false }, { "25P03", false }, { PostgresErrorCodes.InvalidPassword, false },
        { PostgresErrorCodes.UniqueViolation, false }, { PostgresErrorCodes.LockNotAvailable, false },
    };

    [Theory]
    [MemberData(nameof(States))]
    public void Only_a_lost_or_refused_connection_counts(string state, bool lost)
    {
        var fault = new PostgresException("synthetic", "FATAL", "FATAL", state);

        Assert.Equal(lost, DatabaseUnavailableException.Caused(fault));
        Assert.Equal(lost, DatabaseUnavailableException.Caused(new InvalidOperationException("wrapped", fault)));
    }

    [Fact]
    public void A_broken_connection_counts_and_a_slow_query_does_not()
    {
        Assert.True(DatabaseUnavailableException.Caused(new NpgsqlException("read", new IOException("reset"))));
        Assert.True(DatabaseUnavailableException.Caused(new NpgsqlException("connect", new SocketException())));
        Assert.False(DatabaseUnavailableException.Caused(new NpgsqlException("read", new TimeoutException())));
        Assert.False(DatabaseUnavailableException.Caused(new IOException("a file")));
    }

    [Fact]
    public async Task Every_connection_busy_answers_as_unavailable()
    {
        var one = new NpgsqlConnectionStringBuilder(postgres.AppConnectionString) { Timeout = 1, ApplicationName = "busy-pool" }.ConnectionString;
        await using var connections = new DatabaseConnections(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Live"] = one, ["Database:MaxPoolSize"] = "1" }).Build());
        await using var first = new RequestTransaction(connections);
        await first.BeginAsync(Cancel);
        await using var second = new RequestTransaction(connections);

        await Assert.ThrowsAsync<DatabaseUnavailableException>(() => second.BeginAsync(Cancel));
    }

    private static async Task AssertTryAgainAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(2), response.Headers.RetryAfter?.Delta);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync(Cancel);
        Assert.Equal("database_unavailable", JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain("Npgsql", body, StringComparison.Ordinal);
    }
}
