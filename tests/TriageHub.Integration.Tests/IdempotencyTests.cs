using System.Net;
using System.Text.Json;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Integration.Tests;

/// <summary>ADR 0005, LLD §2, review S9: one result per Idempotency-Key, stored with a request hash in the request transaction.</summary>
public class IdempotencyTests(PostgresFixture postgres) : IAsyncLifetime
{
    private TestDatabase _database = null!;
    private PlatformHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await postgres.CreateDatabaseAsync("idempotency", migrateAndSeed: true);
        _host = await PlatformHost.StartAsync(_database);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_resend_returns_the_first_result_without_running_the_command_again()
    {
        var key = Guid.CreateVersion7();

        using var first = await _host.Client.SendAsync(PlatformHost.NewNote(key, Seed.Site1), Cancel);
        using var resend = await _host.Client.SendAsync(PlatformHost.NewNote(key, Seed.Site1), Cancel);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.False(first.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal("true", Assert.Single(resend.Headers.GetValues(IdempotencyHeaders.Replayed)));
        Assert.Equal(first.Headers.Location, resend.Headers.Location);
        Assert.Equal(await first.Content.ReadAsStringAsync(Cancel), await resend.Content.ReadAsStringAsync(Cancel));
        Assert.Equal("application/json; charset=utf-8", resend.Content.Headers.ContentType?.ToString());
        Assert.Equal(1, _host.HandlerRuns);
        Assert.Equal(1L, await NotesAsync());
    }

    [Fact]
    public async Task The_receipt_stores_the_request_hash_site_and_a_thirty_day_expiry()
    {
        var key = Guid.CreateVersion7();
        using var response = await _host.Client.SendAsync(PlatformHost.NewNote(key, Seed.Site1), Cancel);

        var row = await Sql.ScalarAsync<string>(_database.Superuser, $"""
            select site_id || '|' || octet_length(request_hash) || '|' || command_type || '|' || (expires_at - received_at) || '|' || response_status
              from platform.command_receipt where idempotency_key = '{key}'
            """);

        Assert.Equal($"{Seed.Site1}|32|/api/v1/notes|30 days|201", row);
    }

    [Theory]
    [InlineData("different body")]
    [InlineData("different endpoint")]
    [InlineData("different method")]
    public async Task The_same_key_with_a_different_request_is_rejected_with_422(string change)
    {
        var key = Guid.CreateVersion7();
        using var first = await _host.Client.SendAsync(PlatformHost.NewNote(key, Seed.Site1), Cancel);
        var noteId = JsonDocument.Parse(await first.Content.ReadAsStringAsync(Cancel)).RootElement.GetProperty("id").GetGuid();

        var second = change switch
        {
            "different body" => PlatformHost.NewNote(key, Seed.Site1, text: "abdominal pain"),
            "different endpoint" => PlatformHost.Write(HttpMethod.Post, "/api/v1/slow-notes", key, Seed.Site1, new NoteBody("chest pain", "Synthetic Person")),
            _ => PlatformHost.Write(HttpMethod.Delete, $"/api/v1/notes/{noteId}", key, Seed.Site1),
        };
        _host.Gate.SetResult();
        using var response = await _host.Client.SendAsync(second, Cancel);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(1, _host.HandlerRuns);
        Assert.Equal(1L, await NotesAsync());
    }

    [Fact]
    public async Task A_key_used_at_another_site_is_rejected_with_422_and_reveals_nothing()
    {
        var key = Guid.CreateVersion7();
        using var first = await _host.Client.SendAsync(PlatformHost.NewNote(key, Seed.Site1), Cancel);

        using var other = await _host.Client.SendAsync(PlatformHost.NewNote(key, Seed.Site2), Cancel);

        await AssertProblemAsync(other, HttpStatusCode.UnprocessableEntity);
        Assert.DoesNotContain("chest pain", await other.Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
        Assert.Equal(1, _host.HandlerRuns);
    }

    [Fact]
    public async Task A_concurrent_duplicate_waits_for_the_first_and_returns_its_result()
    {
        var key = Guid.CreateVersion7();
        var slow = PlatformHost.Write(HttpMethod.Post, "/api/v1/slow-notes", key, Seed.Site1, new NoteBody("chest pain", "Synthetic Person"));
        var duplicate = PlatformHost.Write(HttpMethod.Post, "/api/v1/slow-notes", key, Seed.Site1, new NoteBody("chest pain", "Synthetic Person"));

        // The first request holds its uncommitted receipt while the handler waits at the gate.
        var firstTask = _host.Client.SendAsync(slow, Cancel);
        await WaitUntilAsync(async () => await Sql.ScalarAsync<long>(_database.Superuser,
            "select count(*) from pg_stat_activity where state = 'idle in transaction' and usename = 'triagehub_app' and datname = current_database()") == 1);

        // The duplicate's receipt insert blocks on the first one's row lock.
        var duplicateTask = _host.Client.SendAsync(duplicate, Cancel);
        await WaitUntilAsync(async () => await Sql.ScalarAsync<long>(_database.Superuser,
            "select count(*) from pg_stat_activity where wait_event_type = 'Lock' and usename = 'triagehub_app' and datname = current_database()") == 1);

        _host.Gate.SetResult();
        using var first = await firstTask;
        using var second = await duplicateTask;

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True(second.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(await first.Content.ReadAsStringAsync(Cancel), await second.Content.ReadAsStringAsync(Cancel));
        Assert.Equal(1, _host.HandlerRuns);
        Assert.Equal(1L, await NotesAsync());
    }

    [Fact]
    public async Task A_concurrent_duplicate_runs_the_command_itself_when_the_first_rolls_back()
    {
        var key = Guid.CreateVersion7();
        HttpRequestMessage Request() => PlatformHost.Write(HttpMethod.Post, "/api/v1/slow-failing-notes", key, Seed.Site1, new NoteBody("chest pain", "Synthetic Person"));

        var firstTask = _host.Client.SendAsync(Request(), Cancel);
        await WaitUntilAsync(async () => await Sql.ScalarAsync<long>(_database.Superuser,
            "select count(*) from pg_stat_activity where state = 'idle in transaction' and usename = 'triagehub_app' and datname = current_database()") == 1);
        var duplicateTask = _host.Client.SendAsync(Request(), Cancel);
        await WaitUntilAsync(async () => await Sql.ScalarAsync<long>(_database.Superuser,
            "select count(*) from pg_stat_activity where wait_event_type = 'Lock' and usename = 'triagehub_app' and datname = current_database()") == 1);

        _host.Gate.SetResult();
        using var first = await firstTask;
        using var second = await duplicateTask;

        // The first rolled back, so the duplicate claimed the key and ran the command (which fails the same way here).
        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, second.StatusCode);
        Assert.False(second.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(2, _host.HandlerRuns);
        Assert.Equal(0L, await Sql.CountAsync(_database.Superuser, "platform.command_receipt"));
    }

    [Fact]
    public async Task A_failed_command_stores_no_receipt_so_a_resend_runs_it_again()
    {
        var key = Guid.CreateVersion7();
        var body = new NoteBody("chest pain", "Synthetic Person");

        using var failed = await _host.Client.SendAsync(PlatformHost.Write(HttpMethod.Post, "/api/v1/failing-notes", key, Seed.Site1, body), Cancel);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(0L, await Sql.CountAsync(_database.Superuser, "platform.command_receipt"));
        Assert.Equal(0L, await NotesAsync());

        using var retried = await _host.Client.SendAsync(PlatformHost.NewNote(key, Seed.Site1), Cancel);
        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
    }

    [Fact]
    public async Task A_stored_client_error_is_replayed_with_its_status()
    {
        var key = Guid.CreateVersion7();

        using var first = await _host.Client.SendAsync(PlatformHost.Write(HttpMethod.Post, "/api/v1/conflicts", key, Seed.Site1), Cancel);
        using var resend = await _host.Client.SendAsync(PlatformHost.Write(HttpMethod.Post, "/api/v1/conflicts", key, Seed.Site1), Cancel);

        await AssertProblemAsync(first, HttpStatusCode.Conflict);
        await AssertProblemAsync(resend, HttpStatusCode.Conflict);
        Assert.True(resend.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(1, _host.HandlerRuns);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-uuid")]
    [InlineData("3f2504e0-4f89-41d3-9a0c-0305e82c3301")] // a version 4 UUID
    public async Task A_write_without_a_UUIDv7_key_is_a_bad_request(string? key)
    {
        var request = PlatformHost.Write(HttpMethod.Post, "/api/v1/notes", key: null, Seed.Site1, new NoteBody("chest pain", "Synthetic Person"));
        if (key is not null)
        {
            request.Headers.Add(IdempotencyHeaders.Key, key);
        }

        using var response = await _host.Client.SendAsync(request, Cancel);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(0, _host.HandlerRuns);
    }

    [Fact]
    public async Task Reads_and_opted_out_writes_need_no_key()
    {
        using var read = await _host.Client.SendAsync(PlatformHost.Write(HttpMethod.Get, $"/api/v1/notes/{Guid.CreateVersion7()}", key: null, Seed.Site1), Cancel);
        using var signIn = await _host.Client.SendAsync(PlatformHost.Write(HttpMethod.Post, "/api/v1/sign-in", key: null, Seed.Site1), Cancel);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
    }

    [Fact]
    public async Task Receipts_are_site_isolated()
    {
        using var response = await _host.Client.SendAsync(PlatformHost.NewNote(Guid.CreateVersion7(), Seed.Site1), Cancel);

        Assert.Equal(1L, await Sql.CountAsync(_database.App, "platform.command_receipt", Sql.SiteScope(Seed.Site1)));
        Assert.Equal(0L, await Sql.CountAsync(_database.App, "platform.command_receipt", Sql.SiteScope(Seed.Site2)));
        Assert.Equal(0L, await Sql.CountAsync(_database.App, "platform.command_receipt"));
    }

    private Task<long> NotesAsync() => Sql.CountAsync(_database.Superuser, "test.note");

    internal static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("title").GetString()));
    }

    internal static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the database state.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}
