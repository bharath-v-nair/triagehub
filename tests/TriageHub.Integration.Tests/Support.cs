using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Integration.Tests;

internal static class Repository
{
    public static readonly string Root = FindRoot();

    public static string Path(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "TriageHub.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}

/// <summary>Applies or reverts every module's migrations, as the migration bundles do in the pipeline.</summary>
internal static class Migrations
{
    public static IReadOnlyList<ModuleDatabase> Modules()
    {
        using var api = new ApiFactory(ApiFactory.UnreachableDatabase);
        return api.Services.GetServices<ModuleDatabase>().ToArray();
    }

    public static async Task UpAsync(string ownerConnectionString)
    {
        foreach (var module in Modules())
        {
            await using var context = module.CreateForMigrations(ownerConnectionString);
            await context.Database.MigrateAsync();
        }
    }

    public static async Task DownAsync(string ownerConnectionString)
    {
        foreach (var module in Modules().Reverse())
        {
            await using var context = module.CreateForMigrations(ownerConnectionString);
            await context.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase);
        }
    }
}

/// <summary>The development seed (<c>deploy/db/seed/dev-seed.sql</c>), run as the system role like the Compose seed service.</summary>
internal static class Seed
{
    public static readonly Guid Site1 = Guid.Parse("01930000-0000-7000-8000-000000000001");
    public static readonly Guid Site2 = Guid.Parse("01930000-0000-7000-8000-000000000002");
    public const int Sites = 7;
    public const int DevicesPerSite = 4;

    public static async Task LoadAsync(string systemConnectionString)
    {
        await using var connection = new NpgsqlConnection(systemConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(await File.ReadAllTextAsync(Repository.Path("deploy", "db", "seed", "dev-seed.sql")), connection);
        await command.ExecuteNonQueryAsync();
    }
}

internal static class Sql
{
    /// <summary>Runs <paramref name="sql"/> in a transaction after the given <c>SET LOCAL</c> lines, then rolls back.</summary>
    public static async Task<T> ScalarAsync<T>(string connectionString, string sql, params (string Name, string Value)[] settings)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var (name, value) in settings)
        {
            await using var set = new NpgsqlCommand("select set_config($1, $2, true)", connection, transaction)
            {
                Parameters = { new() { Value = name }, new() { Value = value } },
            };
            await set.ExecuteNonQueryAsync();
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Runs <paramref name="sql"/> and commits it: test set-up as the superuser.</summary>
    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public static Task<long> CountAsync(string connectionString, string table, params (string Name, string Value)[] settings) =>
        ScalarAsync<long>(connectionString, $"select count(*) from {table}", settings);

    public static (string, string)[] SiteScope(Guid siteId) => [("app.scope", "site"), ("app.site_id", siteId.ToString())];
}
