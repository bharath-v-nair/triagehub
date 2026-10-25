using System.Net;
using System.Text.Json;
using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>ADR 0011, ADR 0015 (S7, per-row SHA-256), N32: every changed row gets an insert-only audit row in the same transaction.</summary>
public class AuditTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly Guid Staff = Guid.Parse("01930000-0000-7000-8000-0000000000aa");

    private TestDatabase _database = null!;
    private PlatformHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await postgres.CreateDatabaseAsync("audit", migrateAndSeed: true);
        _host = await PlatformHost.StartAsync(_database);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private CancellationToken Cancel => TestContext.Current.CancellationToken;

    // Recomputes each row's hash from its stored columns; a differing row has been changed since it was written.
    private const string Verify = """
        select count(*) from audit.audit_log
         where row_hash is distinct from audit.row_hash(id, at, actor_id, role, site_id, device_id, action, entity, entity_id, before, after)
        """;

    [Fact]
    public async Task An_insert_is_audited_with_actor_site_clock_time_and_a_hash_and_no_identifying_values()
    {
        var noteId = await AddNoteAsync();

        var row = await AuditRowAsync("insert");

        Assert.Equal(Staff, row.GetProperty("actor_id").GetGuid());
        Assert.Equal("Nurse", row.GetProperty("role").GetString());
        Assert.Equal(Seed.Site1, row.GetProperty("site_id").GetGuid());
        Assert.Equal("test.note", row.GetProperty("entity").GetString());
        Assert.Equal(noteId.ToString(), row.GetProperty("entity_id").GetString());
        Assert.Equal(TestClock.Start, row.GetProperty("at").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("before").ValueKind);
        var after = row.GetProperty("after");
        Assert.Equal("chest pain", after.GetProperty("text").GetString());
        Assert.Equal(Seed.Site1, after.GetProperty("site_id").GetGuid());
        Assert.Equal("[identifying]", after.GetProperty("patient").GetString());
        Assert.Equal(32, row.GetProperty("hash_bytes").GetInt32());
        Assert.Equal(0L, await Sql.ScalarAsync<long>(_database.Superuser, Verify));

        // The audit id is a UUIDv7 made from the injected clock.
        var id = row.GetProperty("id").GetGuid();
        Assert.Equal(7, id.Version);
        Assert.Equal(TestClock.Start.ToUnixTimeMilliseconds(), UnixMilliseconds(id));
    }

    [Fact]
    public async Task An_update_records_only_the_changed_columns_before_and_after()
    {
        var noteId = await AddNoteAsync();

        using var response = await _host.Client.SendAsync(
            PlatformHost.Write(HttpMethod.Put, $"/api/v1/notes/{noteId}", Guid.CreateVersion7(), Seed.Site1, new NoteBody("breathless", "Synthetic Person")), Cancel);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var row = await AuditRowAsync("update");
        Assert.Equal("""{"text": "chest pain"}""", row.GetProperty("before").GetRawText());
        Assert.Equal("""{"text": "breathless"}""", row.GetProperty("after").GetRawText());
    }

    [Fact]
    public async Task A_delete_records_the_row_as_it_was()
    {
        var noteId = await AddNoteAsync();

        using var response = await _host.Client.SendAsync(PlatformHost.Write(HttpMethod.Delete, $"/api/v1/notes/{noteId}", Guid.CreateVersion7(), Seed.Site1), Cancel);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var row = await AuditRowAsync("delete");
        Assert.Equal("chest pain", row.GetProperty("before").GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("after").ValueKind);
    }

    [Fact]
    public async Task Every_changed_row_gets_its_own_audit_row_and_hash()
    {
        using var response = await _host.Client.SendAsync(
            PlatformHost.Write(HttpMethod.Post, "/api/v1/note-pairs", Guid.CreateVersion7(), Seed.Site1, new NoteBody("chest pain", "Synthetic Person")), Cancel);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(2L, await Sql.ScalarAsync<long>(_database.Superuser, "select count(distinct row_hash) from audit.audit_log where entity = 'test.note'"));
        Assert.Equal(2L, await Sql.ScalarAsync<long>(_database.Superuser, "select count(distinct entity_id) from audit.audit_log"));
    }

    [Fact]
    public async Task A_failed_request_leaves_no_audit_row()
    {
        using var response = await _host.Client.SendAsync(
            PlatformHost.Write(HttpMethod.Post, "/api/v1/failing-notes", Guid.CreateVersion7(), Seed.Site1, new NoteBody("chest pain", "Synthetic Person")), Cancel);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(0L, await Sql.CountAsync(_database.Superuser, "audit.audit_log"));
    }

    [Fact]
    public async Task A_changed_audit_row_no_longer_matches_its_hash()
    {
        await AddNoteAsync();

        await Sql.ExecuteAsync(_database.Superuser, "update audit.audit_log set after = jsonb_set(after, '{text}', '\"edited\"')");

        Assert.Equal(1L, await Sql.ScalarAsync<long>(_database.Superuser, Verify));
    }

    [Fact]
    public async Task The_hash_is_set_by_the_database_whatever_the_writer_sends()
    {
        var matches = await Sql.ScalarAsync<bool>(_database.Superuser, $"""
            with written as (
              insert into audit.audit_log (id, at, site_id, action, entity, row_hash)
              values ('{Guid.CreateVersion7()}', now(), '{Seed.Site1}', 'view', 'test.note', '\x00')
              returning *)
            select row_hash = audit.row_hash(id, at, actor_id, role, site_id, device_id, action, entity, entity_id, before, after) from written
            """);

        Assert.True(matches);
    }

    [Theory]
    [InlineData("triagehub_app", "update audit.audit_log set action = 'x'")]
    [InlineData("triagehub_app", "delete from audit.audit_log")]
    [InlineData("triagehub_app", "truncate audit.audit_log")]
    [InlineData("triagehub_app", "select count(*) from audit.audit_log")]
    [InlineData("triagehub_system", "update audit.audit_log set action = 'x'")]
    [InlineData("triagehub_system", "delete from audit.audit_log")]
    [InlineData("triagehub_app", "delete from audit.audit_log_2026_10")]
    public async Task Runtime_roles_cannot_read_change_or_delete_audit_rows(string role, string sql)
    {
        await AddNoteAsync();
        var connection = role == "triagehub_app" ? _database.App : _database.System;

        var error = await Assert.ThrowsAsync<PostgresException>(() => Sql.ScalarAsync<object>(connection, sql, ("app.scope", role == "triagehub_app" ? "all" : "system")));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        Assert.Equal(1L, await Sql.CountAsync(_database.Superuser, "audit.audit_log"));
    }

    [Fact]
    public async Task A_site_scope_writes_audit_rows_for_its_own_site_only_and_central_reads_can_be_audited()
    {
        var ownSite = await InsertAuditAsync(Seed.Site1, Sql.SiteScope(Seed.Site1));
        var otherSite = await Assert.ThrowsAsync<PostgresException>(() => InsertAuditAsync(Seed.Site2, Sql.SiteScope(Seed.Site1)));
        var unscoped = await Assert.ThrowsAsync<PostgresException>(() => InsertAuditAsync(Seed.Site1));
        var central = await InsertAuditAsync(Seed.Site2, ("app.scope", "all"));

        Assert.Equal(1, ownSite);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, otherSite.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, unscoped.SqlState);
        Assert.Equal(1, central);

        Task<int> InsertAuditAsync(Guid siteId, params (string, string)[] settings) => Sql.ScalarAsync<int>(_database.App, $"""
            insert into audit.audit_log (id, at, site_id, action, entity) values ('{Guid.CreateVersion7()}', now(), '{siteId}', 'view', 'test.note')
            returning 1
            """, settings);
    }

    private async Task<Guid> AddNoteAsync()
    {
        using var response = await _host.Client.SendAsync(PlatformHost.NewNote(Guid.CreateVersion7(), Seed.Site1, staffId: Staff), Cancel);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancel)).RootElement.GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> AuditRowAsync(string action) => JsonDocument.Parse(await Sql.ScalarAsync<string>(_database.Superuser, $"""
        select json_build_object('id', id, 'at', at, 'actor_id', actor_id, 'role', role, 'site_id', site_id, 'entity', entity,
                                 'entity_id', entity_id, 'before', before, 'after', after, 'hash_bytes', octet_length(row_hash))::text
          from audit.audit_log where action = '{action}'
        """)).RootElement;

    private static long UnixMilliseconds(Guid uuid)
    {
        var bytes = uuid.ToByteArray(bigEndian: true);
        return ((long)bytes[0] << 40) | ((long)bytes[1] << 32) | ((long)bytes[2] << 24) | ((long)bytes[3] << 16) | ((long)bytes[4] << 8) | bytes[5];
    }
}
