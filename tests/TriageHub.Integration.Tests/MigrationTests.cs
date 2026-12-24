using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>ADR 0003: module migrations run as the owner role, match the model, and revert cleanly.</summary>
public class MigrationTests(PostgresFixture postgres)
{
    [Fact]
    public void Every_model_change_has_a_migration()
    {
        foreach (var module in Migrations.Modules())
        {
            using var context = module.CreateForMigrations(postgres.OwnerConnectionString);
            Assert.False(context.Database.HasPendingModelChanges(), $"{module.ContextType.Name} has model changes without a migration");
        }
    }

    [Fact]
    public async Task Migrations_revert_to_an_empty_database_and_apply_again()
    {
        var database = await postgres.CreateDatabaseAsync("reversible", migrateAndSeed: false);
        var owner = database.Owner;

        await Migrations.UpAsync(owner);
        Assert.NotEqual(0L, await CountAsync(owner, ObjectsSql));

        // A paper row holds blanks that the older table refuses, and the owner sees no row of it under row-level security.
        await Sql.ExecuteAsync(database.Superuser, """
            insert into analytics.research_visit (research_id, person_id, site_id, day, week_start, brought_dead, unknown_patient, temperature_not_measured, triage_count, source)
            values (gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), '2026-08-03', '2026-08-03', false, false, false, 0, 'paper')
            """);
        await Migrations.DownAsync(owner);
        Assert.Equal(0L, await CountAsync(owner, ObjectsSql));
        Assert.Equal(0L, await CountAsync(owner, "select count(*) from pg_default_acl"));

        await Migrations.UpAsync(owner);
        Assert.NotEqual(0L, await CountAsync(owner, ObjectsSql));
    }

    // Module tables and policies, ignoring EF's own history tables.
    private const string ObjectsSql = """
        select (select count(*) from pg_tables
                 where schemaname not in ('pg_catalog', 'information_schema') and tablename <> '__ef_migrations_history')
             + (select count(*) from pg_policies)
        """;

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
