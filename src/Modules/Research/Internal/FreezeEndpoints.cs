using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Research.Internal;

/// <summary>
/// S15 data freezes (ADR 0033 §9): a locked, dated set of files that an analysis can name. A freeze is never changed; a mistake is
/// fixed by a new freeze that names the old one. Each download is checked against its SHA-256 and logged.
/// </summary>
internal static class FreezeEndpoints
{
    private const int MaxLabel = 100;
    private const int MaxDownloads = 500;

    /// <summary>On the open demo (ADR 0028) anyone may press the button, and a freeze can never be deleted: a few, with a fixed name.</summary>
    private const int DemoFreezes = 5;
    private const int DemoDownloadsAnHour = 60;

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    internal sealed record FreezeBody(string? Label, DateOnly? Cutoff, Guid? Replaces);

    internal sealed record FileInfo(string Name, int? Rows, int Bytes, string Sha256);

    internal sealed record Freeze(Guid Id, int Number, string Label, DateOnly Cutoff, int Visits, int OpenQueries, int? Replaces, DateTimeOffset CreatedAt,
        IReadOnlyList<FileInfo> Files);

    internal sealed record Download(DateTimeOffset At, int Freeze, string File, string Person);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/research/freezes", ListAsync);
        api.MapPost("/research/freezes", CreateAsync).AllowWithoutIdempotencyKey();
        api.MapGet("/research/freezes/{id:guid}/files/{name}", DownloadAsync);
        api.MapGet("/research/downloads", DownloadsAsync);
    }

    private static async Task<IResult> ListAsync(RequestSession session, RequestActor actor, DatabaseConnections connections, IServiceScopeFactory scopes,
        CancellationToken cancel) =>
        session.Refusal(connections) ?? TypedResults.Ok(new { freezes = await scopes.SystemWriteAsync(actor, (system, _) => ReadAsync(system, cancel), cancel) });

    /// <summary>
    /// Most freezes are ready while the person waits. A longer one goes on (202), and the list shows it when it is locked. It does not
    /// run in the request: the request's own transaction is cut after 30 s without work, and the answer would be an error over a freeze
    /// that exists.
    /// </summary>
    private static async Task<IResult> CreateAsync(FreezeBody body, RequestSession session, RequestActor actor, DatabaseConnections connections,
        IServiceScopeFactory scopes, IIdGenerator ids, TimeProvider time, IConfiguration configuration, IHostApplicationLifetime lifetime,
        ILogger<ReportingCopy> logger, CancellationToken cancel)
    {
        if (session.Refusal(connections) is { } refusal)
        {
            return refusal;
        }

        var label = (body.Label ?? "").Trim();
        if (label.Length is 0 or > MaxLabel || label.Any(char.IsControl) || body.Cutoff is not { } cutoff)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_freeze", "A label of 1 to 100 characters, and a last day");
        }

        var (demo, person) = (configuration.GetValue("Demo:Enabled", false), session.StaffId!.Value);
        var work = Task.Run(() => LockAsync(label, cutoff, body.Replaces, person, demo, actor, connections, scopes, ids, time, lifetime.ApplicationStopping), CancellationToken.None);
        if (await Task.WhenAny(work, Task.Delay(Wait, cancel)) == work)
        {
            return await work;
        }

        _ = work.ContinueWith(w => logger.LogError(w.Exception, "A data freeze failed after its request had ended"), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        cancel.ThrowIfCancellationRequested();
        return TypedResults.Accepted("/api/v1/research/freezes");
    }

    private static Task<IResult> LockAsync(string label, DateOnly cutoff, Guid? replaces, Guid person, bool demo, RequestActor actor, DatabaseConnections connections,
        IServiceScopeFactory scopes, IIdGenerator ids, TimeProvider time, CancellationToken cancel) =>
        scopes.SystemWriteAsync<IResult>(actor, async (system, audit) =>
        {
            // Holds off a refresh, so that every file and the time in the README come from one state of the copy. Also one freeze at a time.
            await using (var alone = system.CreateCommand(ReportingCopy.TryAlone))
            {
                if (await alone.ExecuteScalarAsync(cancel) is not true)
                {
                    return Problems.Result(StatusCodes.Status409Conflict, "copy_refreshing", "The reporting copy is being refreshed. Try again in a minute.");
                }
            }

            DateTimeOffset? refreshed;
            await using (var last = system.CreateCommand("select max(started_at) from research.refresh_run"))
            {
                refreshed = await last.ExecuteScalarAsync(cancel) is DateTime at ? new DateTimeOffset(at) : null;
            }

            // The copy holds a whole day only when it was made after that day ended.
            if (refreshed is null || cutoff >= DateOnly.FromDateTime(refreshed.Value.ToOffset(TimeSpan.FromHours(5.5)).DateTime))
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "day_not_finished", "The last day must be over when the study data was refreshed. Refresh it, or choose an earlier day.");
            }

            var freezes = await ReadAsync(system, cancel);
            var previous = freezes.FirstOrDefault(f => f.Id == replaces);
            if (replaces is not null && previous is null)
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "invalid_freeze", "The freeze to replace does not exist");
            }

            var number = freezes.Select(f => f.Number).DefaultIfEmpty().Max() + 1;
            if (demo && freezes.Count >= DemoFreezes)
            {
                return Problems.Result(StatusCodes.Status409Conflict, "demo_limit", $"This demo keeps {DemoFreezes} freezes. Open one from the list.");
            }

            label = demo ? $"Demo freeze {number}" : label;

            // A label is used once. It also stops a second copy when a slow request seems to fail and the person tries again.
            if (freezes.Any(f => string.Equals(f.Label, label, StringComparison.OrdinalIgnoreCase)))
            {
                return Problems.Result(StatusCodes.Status409Conflict, "label_used", "A freeze with this label exists already. Look for it in the list, or choose another label.");
            }

            var (id, created) = (ids.NewId(), time.GetUtcNow());
            var set = await FreezeBuild.ReadAsync(system, connections, cutoff, cancel);
            if (set.Visits.Rows == 0)
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "no_visits", "No visits up to this day");
            }

            var files = FreezeBuild.Files(number, label, cutoff, refreshed.Value, created, previous?.Number, set);
            await InsertAsync(system, id, number, label, cutoff, refreshed.Value, created, replaces, person, set, files, cancel);
            await audit.WriteAsync([new AuditEntry("research.freeze.create", "research.freeze", id.ToString(), null, null,
                new JsonObject { ["number"] = number, ["cutoff"] = cutoff.ToString("O"), ["visits"] = set.Visits.Rows })], cancel);
            return TypedResults.Created($"/api/v1/research/freezes/{id}", new { id, number });
        }, cancel);

    private static async Task InsertAsync(RequestTransaction system, Guid id, int number, string label, DateOnly cutoff, DateTimeOffset refreshed, DateTimeOffset created,
        Guid? replaces, Guid person, FrozenSet set, List<FreezeFile> files, CancellationToken cancel)
    {
        static NpgsqlParameter Json(JsonNode node) => new() { Value = node.ToJsonString(), NpgsqlDbType = NpgsqlDbType.Jsonb };
        await using (var insert = system.CreateCommand("""
            insert into research.freeze (id, number, label, cutoff, criteria, counts, open_queries, previous_id, created_by, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)
            """, id, number, label, cutoff,
            Json(new JsonObject { ["lastDay"] = cutoff.ToString("O"), ["sites"] = "all", ["training"] = false, ["dataRefreshedAt"] = refreshed.ToString("O"), ["smallGroupUnder"] = FreezeBuild.SmallGroup }),
            Json(new JsonObject
            {
                ["visits"] = set.Visits.Rows,
                ["people"] = set.People,
                ["ageBandHidden"] = set.Hidden,
                ["perSite"] = new JsonObject(set.PerSite.Select(s => KeyValuePair.Create(s.Key, (JsonNode?)s.Value))),
            }),
            set.OpenQueries, new NpgsqlParameter { Value = (object?)replaces ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid }, person, created))
        {
            await insert.ExecuteNonQueryAsync(cancel);
        }

        foreach (var file in files)
        {
            await using var insert = system.CreateCommand("insert into research.freeze_file (freeze_id, name, rows, bytes, sha256, content) values ($1, $2, $3, $4, $5, $6)",
                id, file.Name, new NpgsqlParameter { Value = (object?)file.Rows ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Integer }, file.Bytes, file.Sha256, file.Content);
            await insert.ExecuteNonQueryAsync(cancel);
        }
    }

    private static async Task<IResult> DownloadAsync(Guid id, string name, RequestSession session, RequestActor actor, DatabaseConnections connections,
        IServiceScopeFactory scopes, IIdGenerator ids, TimeProvider time, IConfiguration configuration, CancellationToken cancel)
    {
        if (session.Refusal(connections) is { } refusal)
        {
            return refusal;
        }

        return await scopes.SystemWriteAsync(actor, async (system, audit) =>
        {
            if (configuration.GetValue("Demo:Enabled", false))
            {
                await using var recent = system.CreateCommand("select count(*) from research.download where at > $1", time.GetUtcNow().AddHours(-1));
                if ((long)(await recent.ExecuteScalarAsync(cancel))! >= DemoDownloadsAnHour)
                {
                    return Problems.Result(StatusCodes.Status409Conflict, "demo_limit", "This demo has given out its files for this hour. Try again later.");
                }
            }

            (int Number, string Sha256, byte[] Content) file;
            await using (var read = system.CreateCommand("""
                select f.number, x.sha256, x.content from research.freeze_file x join research.freeze f on f.id = x.freeze_id where f.id = $1 and x.name = $2
                """, id, name))
            await using (var reader = await read.ExecuteReaderAsync(cancel))
            {
                if (!await reader.ReadAsync(cancel))
                {
                    return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No such file in this freeze");
                }

                file = (reader.GetInt32(0), reader.GetString(1), reader.GetFieldValue<byte[]>(2));
            }

            if (!FreezeFile.Matches(file.Content, file.Sha256))
            {
                return Problems.Result(StatusCodes.Status500InternalServerError, "file_changed", "This file no longer matches its SHA-256. Do not use this freeze.");
            }

            await using (var log = system.CreateCommand("insert into research.download (id, freeze_id, file, staff_id, at) values ($1, $2, $3, $4, $5)",
                ids.NewId(), id, name, session.StaffId!.Value, time.GetUtcNow()))
            {
                await log.ExecuteNonQueryAsync(cancel);
            }

            await audit.WriteAsync([new AuditEntry("research.freeze.download", "research.freeze", id.ToString(), null, null, new JsonObject { ["file"] = name })], cancel);
            return TypedResults.Stream(FreezeFile.Plain(file.Content), "application/octet-stream", $"triagehub-freeze-{file.Number}-{name}");
        }, cancel);
    }

    private static async Task<IResult> DownloadsAsync(RequestSession session, RequestActor actor, DatabaseConnections connections, IServiceScopeFactory scopes,
        CancellationToken cancel)
    {
        if (session.Refusal(connections) is { } refusal)
        {
            return refusal;
        }

        return TypedResults.Ok(new
        {
            downloads = await scopes.SystemWriteAsync(actor, async (system, _) =>
            {
                await using var command = system.CreateCommand($"""
                    select d.at, f.number, d.file, coalesce(s.display_name, '') from research.download d
                      join research.freeze f on f.id = d.freeze_id left join identity.staff s on s.id = d.staff_id
                     order by d.at desc, d.id desc limit {MaxDownloads}
                    """);
                await using var reader = await command.ExecuteReaderAsync(cancel);
                var rows = new List<Download>();
                while (await reader.ReadAsync(cancel))
                {
                    rows.Add(new(reader.GetFieldValue<DateTimeOffset>(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3)));
                }

                return rows;
            }, cancel),
        });
    }

    private static async Task<List<Freeze>> ReadAsync(RequestTransaction system, CancellationToken cancel)
    {
        await using var command = system.CreateCommand("""
            select f.id, f.number, f.label, f.cutoff, (f.counts ->> 'visits')::int, f.open_queries, p.number, f.created_at, x.name, x.rows, x.bytes, x.sha256
              from research.freeze f
              left join research.freeze p on p.id = f.previous_id
              join research.freeze_file x on x.freeze_id = f.id
             order by f.number desc, array_position(array['visits.csv', 'data-queries.csv', 'data-dictionary.csv', 'README.txt', 'manifest.json'], x.name)
            """);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var freezes = new List<Freeze>();
        while (await reader.ReadAsync(cancel))
        {
            var id = reader.GetGuid(0);
            if (freezes.Count == 0 || freezes[^1].Id != id)
            {
                freezes.Add(new(id, reader.GetInt32(1), reader.GetString(2), reader.GetFieldValue<DateOnly>(3), reader.GetInt32(4), reader.GetInt32(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.GetFieldValue<DateTimeOffset>(7), new List<FileInfo>()));
            }

            ((List<FileInfo>)freezes[^1].Files).Add(new(reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetInt32(9), reader.GetInt32(10), reader.GetString(11)));
        }

        return freezes;
    }
}
