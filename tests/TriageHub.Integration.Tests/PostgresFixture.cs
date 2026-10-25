using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(TriageHub.Integration.Tests.PostgresFixture))]

namespace TriageHub.Integration.Tests;

/// <summary>
/// One PostgreSQL 18 container for the whole test run, set up as in deployment: the roles from
/// <c>deploy/db/init</c>, every module's migrations applied as the owner, the development seed loaded as the system role.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Database = "triagehub";

    // Test-only passwords for a throwaway container.
    private const string OwnerPassword = "owner-test";
    private const string AppPassword = "app-test";
    private const string SystemPassword = "system-test";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18")
        .WithDatabase(Database)
        .WithEnvironment("TRIAGEHUB_OWNER_PASSWORD", OwnerPassword)
        .WithEnvironment("TRIAGEHUB_APP_PASSWORD", AppPassword)
        .WithEnvironment("TRIAGEHUB_SYSTEM_PASSWORD", SystemPassword)
        .WithResourceMapping(new DirectoryInfo(Repository.Path("deploy", "db", "init")), "/docker-entrypoint-initdb.d/")
        .Build();

    /// <summary>The image's superuser: creates test databases only.</summary>
    public string SuperuserConnectionString => _container.GetConnectionString();

    public string OwnerConnectionString => As("triagehub_owner", OwnerPassword);

    public string AppConnectionString => As("triagehub_app", AppPassword);

    public string SystemConnectionString => As("triagehub_system", SystemPassword);

    public string As(string role, string password, string database = Database) =>
        new NpgsqlConnectionStringBuilder(SuperuserConnectionString) { Username = role, Password = password, Database = database }.ConnectionString;

    /// <summary>A new, empty database owned by the owner role; migrated and seeded when asked.</summary>
    public async Task<TestDatabase> CreateDatabaseAsync(string prefix, bool migrateAndSeed)
    {
        var name = prefix + "_" + Guid.NewGuid().ToString("N")[..8];
        await using (var connection = new NpgsqlConnection(SuperuserConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"create database {name} owner triagehub_owner", connection);
            await command.ExecuteNonQueryAsync();
        }

        var database = new TestDatabase(
            As("triagehub_owner", OwnerPassword, name), As("triagehub_app", AppPassword, name), As("triagehub_system", SystemPassword, name));
        if (migrateAndSeed)
        {
            await Migrations.UpAsync(database.Owner);
            await Seed.LoadAsync(database.System);
        }

        return database;
    }

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        await Migrations.UpAsync(OwnerConnectionString);
        await Seed.LoadAsync(SystemConnectionString);
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}

public sealed record TestDatabase(string Owner, string App, string System);
