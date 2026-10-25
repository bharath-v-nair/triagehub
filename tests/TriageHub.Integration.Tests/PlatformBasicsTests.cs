using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Integration.Tests;

/// <summary>LLD §2: RFC 9457 problem details, never stack traces; the clock and UUIDv7 ids are injectable.</summary>
public class PlatformBasicsTests(PostgresFixture postgres)
{
    private CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_unknown_api_route_is_a_problem_with_a_trace_id()
    {
        await using var api = new ApiFactory(postgres.AppConnectionString, postgres.SystemConnectionString);

        using var response = await api.CreateClient().GetAsync("/api/v1/no-such-route", Cancel);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancel)).RootElement;
        Assert.Equal(404, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task An_unhandled_exception_is_a_problem_without_the_exception_text()
    {
        var database = await postgres.CreateDatabaseAsync("problems", migrateAndSeed: true);
        await using var host = await PlatformHost.StartAsync(database);

        using var response = await host.Client.SendAsync(PlatformHost.Write(HttpMethod.Post, "/api/v1/throws", Guid.CreateVersion7(), Seed.Site1), Cancel);

        await IdempotencyTests.AssertProblemAsync(response, HttpStatusCode.InternalServerError);
        var body = await response.Content.ReadAsStringAsync(Cancel);
        Assert.DoesNotContain("secret detail", body, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", body, StringComparison.Ordinal);
        Assert.Equal(0L, await Sql.CountAsync(database.Superuser, "platform.command_receipt"));
    }

    [Fact]
    public void Ids_are_UUIDv7_from_the_injected_clock_and_increase_with_it()
    {
        var clock = new TestClock();
        var ids = new UuidV7Generator(clock);

        var first = ids.NewId();
        clock.Now = clock.Now.AddMilliseconds(1);
        var second = ids.NewId();

        Assert.Equal(7, first.Version);
        Assert.StartsWith(TestClock.Start.ToUnixTimeMilliseconds().ToString("x12"), first.ToString("N"), StringComparison.Ordinal);
        Assert.True(string.CompareOrdinal(first.ToString("N"), second.ToString("N")) < 0);
    }

    [Fact]
    public async Task The_host_registers_the_system_clock_and_the_UUIDv7_generator()
    {
        await using var api = new ApiFactory(ApiFactory.UnreachableDatabase);

        Assert.Same(TimeProvider.System, api.Services.GetRequiredService<TimeProvider>());
        Assert.IsType<UuidV7Generator>(api.Services.GetRequiredService<IIdGenerator>());
    }
}
