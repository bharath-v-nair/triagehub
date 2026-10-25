using System.Net;

namespace TriageHub.Integration.Tests;

public class HealthTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Live_is_healthy_without_a_database()
    {
        await using var api = new ApiFactory(ApiFactory.UnreachableDatabase);

        var response = await api.CreateClient().GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Ready_is_healthy_when_the_database_answers()
    {
        await using var api = new ApiFactory(postgres.AppConnectionString);

        var response = await api.CreateClient().GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(ApiFactory.UnreachableDatabase)]
    [InlineData("")]
    public async Task Ready_is_unavailable_without_a_database_and_says_nothing_more(string connectionString)
    {
        await using var api = new ApiFactory(connectionString);

        var response = await api.CreateClient().GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Ready_under_load_holds_at_most_one_connection_and_answers_quickly()
    {
        await using var api = new ApiFactory(postgres.AppConnectionString);
        var client = api.CreateClient();
        var started = DateTime.UtcNow;

        for (var round = 0; round < 3; round++)
        {
            var responses = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => client.GetAsync("/health/ready", TestContext.Current.CancellationToken)));
            Assert.All(responses, response => Assert.Contains(response.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable }));
            Assert.InRange(await ReadyConnectionsAsync(), 0, 1);
        }

        Assert.InRange(DateTime.UtcNow - started, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    private Task<long> ReadyConnectionsAsync() => Sql.ScalarAsync<long>(postgres.SuperuserConnectionString,
        "select count(*) from pg_stat_activity where application_name = 'triagehub-ready'");
}
