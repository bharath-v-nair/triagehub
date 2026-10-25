using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(TriageHub.Integration.Tests.PostgresFixture))]

namespace TriageHub.Integration.Tests;

/// <summary>One PostgreSQL 18 container for the whole test run.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18").Build();

    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
