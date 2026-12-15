using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(TriageHub.Integration.Tests.PostgresFixture))]

namespace TriageHub.Integration.Tests;

/// <summary>
/// One PostgreSQL 18 container (with pgvector, as deployed) for the whole test run, set up as in deployment: the roles from
/// <c>deploy/db/init</c>, every module's migrations applied as the owner, the development seed loaded as the system role.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Database = "triagehub";

    // Test-only passwords for a throwaway container.
    private const string OwnerPassword = "owner-test";
    private const string AppPassword = "app-test";
    private const string SystemPassword = "system-test";
    private const string AnalystPassword = "analyst-test";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("pgvector/pgvector:pg18")
        .WithDatabase(Database)
        .WithEnvironment("TRIAGEHUB_OWNER_PASSWORD", OwnerPassword)
        .WithEnvironment("TRIAGEHUB_APP_PASSWORD", AppPassword)
        .WithEnvironment("TRIAGEHUB_SYSTEM_PASSWORD", SystemPassword)
        .WithEnvironment("TRIAGEHUB_ANALYST_PASSWORD", AnalystPassword)
        .WithResourceMapping(new DirectoryInfo(Repository.Path("deploy", "db", "init")), "/docker-entrypoint-initdb.d/")
        .WithResourceMapping(new DirectoryInfo(Repository.Path("deploy", "ops")), "/opt/ops/")
        .Build();

    /// <summary>The image's superuser: creates test databases only.</summary>
    public string SuperuserConnectionString => _container.GetConnectionString();

    /// <summary>Runs a command inside the container (the ops scripts need the server's own pg_dump and psql, version 18).</summary>
    public async Task<(int ExitCode, string Output, string Stdout)> ExecAsync(IReadOnlyDictionary<string, string> environment, params string[] command)
    {
        // `env` sets the variables for the script only; each command word is passed on as its own argument.
        var arguments = new List<string> { "env" };
        arguments.AddRange(environment.Select(e => $"{e.Key}={e.Value}"));
        arguments.AddRange(command);
        var result = await _container.ExecAsync(arguments);
        return ((int)(result.ExitCode ?? -1), result.Stdout + result.Stderr, result.Stdout);
    }

    /// <summary>A superuser URL (to the given database) as the ops scripts take it; for a throwaway test container only.</summary>
    public string SuperuserUrl(string database)
    {
        var superuser = new NpgsqlConnectionStringBuilder(SuperuserConnectionString);
        return $"postgresql://{superuser.Username}:{superuser.Password}@localhost:5432/{database}?sslmode=disable";
    }

    public string OwnerConnectionString => As("triagehub_owner", OwnerPassword);

    public string AppConnectionString => As("triagehub_app", AppPassword);

    public string SystemConnectionString => As("triagehub_system", SystemPassword);

    public string AnalystConnectionString => As("triagehub_analyst", AnalystPassword);

    public string As(string role, string password, string database = Database) =>
        new NpgsqlConnectionStringBuilder(SuperuserConnectionString) { Username = role, Password = password, Database = database }.ConnectionString;

    /// <summary>
    /// A new, empty database owned by the owner role; migrated and seeded when asked. Its connections are not pooled,
    /// so the many short-lived test databases do not leave idle connections holding the server's slots.
    /// </summary>
    public async Task<TestDatabase> CreateDatabaseAsync(string prefix, bool migrateAndSeed)
    {
        var name = prefix + "_" + Guid.NewGuid().ToString("N")[..8];
        await using (var connection = new NpgsqlConnection(SuperuserConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"create database {name} owner triagehub_owner", connection);
            await command.ExecuteNonQueryAsync();
        }

        static string Unpooled(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;
        var database = new TestDatabase(
            Unpooled(As("triagehub_owner", OwnerPassword, name)), Unpooled(As("triagehub_app", AppPassword, name)),
            Unpooled(As("triagehub_system", SystemPassword, name)), Unpooled(As("triagehub_analyst", AnalystPassword, name)),
            Unpooled(new NpgsqlConnectionStringBuilder(SuperuserConnectionString) { Database = name }.ConnectionString));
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

/// <param name="Superuser">Bypasses row-level security and grants: for test set-up and inspection only.</param>
public sealed record TestDatabase(string Owner, string App, string System, string Analyst, string Superuser);
