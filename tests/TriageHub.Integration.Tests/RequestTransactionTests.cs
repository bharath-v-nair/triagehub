using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Integration.Tests;

/// <summary>ADR 0015 B8 and S7(a): one request transaction on one connection, shared by every module DbContext, scoped with SET LOCAL.</summary>
public class RequestTransactionTests(PostgresFixture postgres) : IAsyncLifetime
{
    // Requests here commit rows, so they get their own database and never change the shared seed.
    private TestDatabase _database = null!;
    private ApiFactory _api = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await postgres.CreateDatabaseAsync("requests", migrateAndSeed: true);
        _api = new ApiFactory(_database.App, _database.System);
    }

    public ValueTask DisposeAsync() => _api.DisposeAsync();

    private CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_module_context_shares_the_request_connection_and_transaction()
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);

        var contexts = Contexts(scope.ServiceProvider);

        Assert.NotEmpty(contexts);
        Assert.All(contexts, context =>
        {
            Assert.Same(transaction.Connection, context.Database.GetDbConnection());
            Assert.Same(transaction.Transaction, context.Database.CurrentTransaction?.GetDbTransaction());
        });
    }

    [Fact]
    public async Task A_context_cannot_be_created_before_the_request_transaction_begins()
    {
        await using var scope = _api.Services.CreateAsyncScope();

        var error = Assert.Throws<InvalidOperationException>(() => Contexts(scope.ServiceProvider));

        Assert.Contains("request transaction", error.Message, StringComparison.Ordinal);
    }

    /// <summary>SQL after the commit would run outside the transaction and without the site scope. A second commit has nothing to do.</summary>
    [Fact]
    public async Task Nothing_uses_the_database_after_the_commit()
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);
        await transaction.CommitAsync(Cancel);
        await transaction.CommitAsync(Cancel);

        Assert.Contains("is over", Assert.Throws<InvalidOperationException>(() => transaction.CreateCommand("select 1")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_command_outside_the_request_transaction_is_refused()
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);
        await transaction.ApplyScopeAsync(SiteScope.Site(Seed.Site1), Cancel);
        var context = Contexts(scope.ServiceProvider).First();

        context.Database.UseTransaction(null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CountDevicesAsync(context));
    }

    [Fact]
    public async Task Context_reads_see_only_the_scoped_site()
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);
        await transaction.ApplyScopeAsync(SiteScope.Site(Seed.Site1), Cancel);

        Assert.All(Contexts(scope.ServiceProvider), context =>
            Assert.Equal(Seed.DevicesPerSite, CountDevicesAsync(context).GetAwaiter().GetResult()));
    }

    [Fact]
    public async Task Context_reads_without_a_scope_see_nothing()
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);

        Assert.Equal(0, await CountDevicesAsync(Contexts(scope.ServiceProvider).First()));
    }

    [Fact]
    public async Task System_transaction_sees_every_site()
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(Cancel);

        Assert.Equal(SiteScope.System, transaction.Scope);
        Assert.Equal(Seed.Sites * Seed.DevicesPerSite, await CountDevicesAsync(Contexts(scope.ServiceProvider).First()));
    }

    [Fact]
    public async Task The_scope_is_set_once_per_transaction()
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);
        await transaction.ApplyScopeAsync(SiteScope.Site(Seed.Site1), Cancel);

        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.ApplyScopeAsync(SiteScope.Site(Seed.Site2), Cancel));
    }

    [Fact]
    public void Every_site_scoped_entity_has_a_query_filter()
    {
        using var scope = _api.Services.CreateScope();
        foreach (var module in scope.ServiceProvider.GetServices<ModuleDatabase>())
        {
            using var context = module.CreateForMigrations(_database.Owner);
            foreach (var entity in context.Model.GetEntityTypes().Where(entity => entity.FindProperty("SiteId") is not null))
            {
                Assert.True(entity.GetDeclaredQueryFilters().Count > 0, $"{entity.DisplayName()} has no site query filter");
            }
        }
    }

    [Fact]
    public void Live_and_system_pools_are_capped_by_configuration()
    {
        var connections = _api.Services.GetRequiredService<DatabaseConnections>();

        Assert.Equal(DatabaseConnections.DefaultMaxPoolSize, new NpgsqlConnectionStringBuilder(connections.Live.ConnectionString).MaxPoolSize);
        Assert.Equal(DatabaseConnections.DefaultMaxPoolSize, new NpgsqlConnectionStringBuilder(connections.System.ConnectionString).MaxPoolSize);
    }

    [Fact]
    public async Task A_request_commits_when_its_handler_succeeds()
    {
        var id = Guid.CreateVersion7();

        var response = await SendAsync(id, fail: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await CountDeviceAsync(id));
    }

    [Fact]
    public async Task A_request_rolls_back_when_its_handler_fails()
    {
        var id = Guid.CreateVersion7();

        // The test server hands the handler's exception to the caller.
        await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(id, fail: true));

        Assert.Equal(0L, await CountDeviceAsync(id));
    }

    [Fact]
    public async Task Endpoints_outside_the_transactional_group_open_no_transaction()
    {
        await using var app = await TestAppAsync();

        var response = await app.GetTestClient().GetAsync("/plain", Cancel);

        Assert.Equal("False", await response.Content.ReadAsStringAsync(Cancel));
    }

    private static IReadOnlyList<DbContext> Contexts(IServiceProvider services) =>
        services.GetServices<ModuleDatabase>().Select(module => (DbContext)services.GetRequiredService(module.ContextType)).ToArray();

    private static Task<int> CountDevicesAsync(DbContext context) =>
        context.Database.SqlQueryRaw<int>("select count(*)::int as \"Value\" from identity.device").SingleAsync();

    private Task<long> CountDeviceAsync(Guid id) =>
        Sql.ScalarAsync<long>(_database.System, $"select count(*) from identity.device where id = '{id}'", ("app.scope", "system"));

    private async Task<HttpResponseMessage> SendAsync(Guid deviceId, bool fail)
    {
        await using var app = await TestAppAsync();
        return await app.GetTestClient().PostAsync($"/api/devices/{deviceId}?fail={fail}", null, Cancel);
    }

    /// <summary>A minimal host with the same persistence wiring as the API and two test endpoints.</summary>
    private async Task<WebApplication> TestAppAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["ConnectionStrings:Live"] = _database.App;
        builder.Configuration["ConnectionStrings:System"] = _database.System;
        builder.Services.AddPersistence(builder.Configuration);

        var app = builder.Build();
        app.UseRouting();
        app.UseRequestTransaction();
        app.MapGet("/plain", (RequestTransaction transaction) => transaction.IsActive.ToString());
        app.MapGroup("/api").RequireRequestTransaction().MapPost("/devices/{id:guid}", async (Guid id, bool fail, RequestTransaction transaction, CancellationToken cancel) =>
        {
            await transaction.ApplyScopeAsync(SiteScope.Site(Seed.Site1), cancel);
            await using var insert = new NpgsqlCommand(
                $"insert into identity.device (id, site_id, kind, label, enrolled_at) values ('{id}', '{Seed.Site1}', 'tablet', 'request test', now())",
                transaction.Connection, transaction.Transaction);
            await insert.ExecuteNonQueryAsync(cancel);
            return fail ? throw new InvalidOperationException("handler failed") : Results.Ok();
        });
        await app.StartAsync(Cancel);
        return app;
    }
}
