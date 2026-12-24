using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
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
    private const int SmallGroup = 5;
    private const int MaxDownloads = 500;

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal sealed record FreezeBody(string? Label, DateOnly? Cutoff, Guid? Replaces);

    internal sealed record FileInfo(string Name, int? Rows, int Bytes, string Sha256);

    internal sealed record Freeze(Guid Id, int Number, string Label, DateOnly Cutoff, int Visits, int OpenQueries, int? Replaces, DateTimeOffset CreatedAt,
        IReadOnlyList<FileInfo> Files);

    internal sealed record Download(DateTimeOffset At, int Freeze, string File, string Person);

    // The frozen set: visits up to the cut-off, without the age band where fewer than five people share it with that sex.
    private static readonly string Frozen = $"""
        with chosen as (select * from analytics.research_visit where day <= $1),
        small as (select sex, age_band from chosen where age_band is not null group by 1, 2 having count(distinct person_id) < {SmallGroup}),
        f as (select c.*, k.age_band is not null as hidden from chosen c left join small k on k.age_band = c.age_band and k.sex is not distinct from c.sex)
        """;

    private static readonly string VisitsSql = $"""
        {Frozen}
        select f.hidden, f.person_id, v.code, {string.Join(", ", Dictionary.Visits.Select(v =>
            v.Name == "age_band" ? "case when f.hidden then null else f.age_band end" : v.Sql.Replace("s.code", "v.code", StringComparison.Ordinal)))}
          from f cross join lateral (select $2::jsonb ->> f.site_id::text as code) v
         order by f.arrived_at, f.research_id
        """;

    private static readonly string[] QueryHeader =
        ["query_id", "research_id", "site", "check", "field", "old_value", "status", "answer", "new_value", "raised_at", "answered_at", "closed_at"];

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

    private static async Task<IResult> CreateAsync(FreezeBody body, RequestSession session, RequestActor actor, DatabaseConnections connections,
        IServiceScopeFactory scopes, IIdGenerator ids, TimeProvider time, CancellationToken cancel)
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

        return await scopes.SystemWriteAsync(actor, async (system, audit) =>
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
            var previous = freezes.FirstOrDefault(f => f.Id == body.Replaces);
            if (body.Replaces is not null && previous is null)
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "invalid_freeze", "The freeze to replace does not exist");
            }

            var (id, number, created) = (ids.NewId(), freezes.Select(f => f.Number).DefaultIfEmpty().Max() + 1, time.GetUtcNow());
            var set = await BuildAsync(system, connections, cutoff, cancel);
            if (set.Rows.Count == 0)
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "no_visits", "No visits up to this day");
            }

            var files = Files(number, label, cutoff, refreshed.Value, created, previous?.Number, set);
            await InsertAsync(system, id, number, label, cutoff, refreshed.Value, created, body.Replaces, session.StaffId!.Value, set, files, cancel);
            await audit.WriteAsync([new AuditEntry("research.freeze.create", "research.freeze", id.ToString(), null, null,
                new JsonObject { ["number"] = number, ["cutoff"] = cutoff.ToString("O"), ["visits"] = set.Rows.Count })], cancel);
            return TypedResults.Created($"/api/v1/research/freezes/{id}", new { id, number });
        }, cancel);
    }

    /// <summary>What goes into the files, read once.</summary>
    private sealed record FrozenSet(List<string?[]> Rows, int People, int Hidden, SortedDictionary<string, int> PerSite, List<string?[]> Queries, int OpenQueries,
        List<(string Check, long Count)> StillFound);

    private static async Task<FrozenSet> BuildAsync(RequestTransaction system, DatabaseConnections connections, DateOnly cutoff, CancellationToken cancel)
    {
        string codes;
        await using (var command = system.CreateCommand("select jsonb_object_agg(id, code)::text from trial.site"))
        {
            codes = (string)(await command.ExecuteScalarAsync(cancel))!;
        }

        var people = new HashSet<Guid>();
        var hidden = 0;
        var perSite = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var (rows, found) = await connections.ReadCopyAsync(async copy => (
            await copy.RowsAsync(VisitsSql, r =>
            {
                hidden += r.GetBoolean(0) ? 1 : 0;
                people.Add(r.GetGuid(1));
                perSite[r.GetString(2)] = perSite.GetValueOrDefault(r.GetString(2)) + 1;
                return Cells(r, 3);
            }, cancel, cutoff, new NpgsqlParameter { Value = codes, NpgsqlDbType = NpgsqlDbType.Text }),
            await copy.RowsAsync($"""
                select c.code, count(*) from analytics.research_visit v
                  cross join lateral (values {string.Join(", ", Checks.All.Select(c => $"('{c.Code}', {c.Found})"))}) c (code, hit)
                 where c.hit and v.day <= $1 group by 1 order by 1
                """, r => (r.GetString(0), r.GetInt64(1)), cancel, cutoff)), cancel);

        const string At = "'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"'";
        await using var read = system.CreateCommand($"""
            select q.id::text, q.research_id::text, s.code, q.check_code, q.field, q.old_value, q.status, q.answer, q.new_value,
                   to_char(q.raised_at at time zone 'utc', {At}), to_char(q.answered_at at time zone 'utc', {At}), to_char(q.closed_at at time zone 'utc', {At})
              from research.data_query q
              join trial.site s on s.id = q.site_id
              join analytics.research_visit v on v.research_id = q.research_id
             where v.day <= $1
             order by q.raised_at, q.id
            """, cutoff);
        await using var reader = await read.ExecuteReaderAsync(cancel);
        var queries = new List<string?[]>();
        while (await reader.ReadAsync(cancel))
        {
            queries.Add(Cells(reader, 0));
        }

        return new(rows, people.Count, hidden, perSite, queries, queries.Count(q => q[6] != "closed"), found);
    }

    private static string?[] Cells(NpgsqlDataReader reader, int from) =>
        [.. Enumerable.Range(from, reader.FieldCount - from).Select(i => reader.IsDBNull(i) ? null : reader.GetString(i))];

    private static List<FreezeFile> Files(int number, string label, DateOnly cutoff, DateTimeOffset refreshed, DateTimeOffset created, int? replaces, FrozenSet set)
    {
        var files = new List<FreezeFile>
        {
            FreezeFile.Of("visits.csv", set.Rows.Count, Csv.Of(Dictionary.Visits.Select(v => v.Name), set.Rows)),
            FreezeFile.Of("data-queries.csv", set.Queries.Count, Csv.Of(QueryHeader, set.Queries)),
            FreezeFile.Of("data-dictionary.csv", Dictionary.Visits.Count,
                Csv.Of(["variable", "type", "values", "meaning"], Dictionary.Visits.Select(v => new[] { v.Name, v.Type, v.Values, v.Meaning }))),
        };
        files.Add(FreezeFile.Of("README.txt", null, Readme(number, label, cutoff, refreshed, created, replaces, set)));
        files.Add(FreezeFile.Of("manifest.json", null, new JsonObject
        {
            ["freeze"] = number,
            ["label"] = label,
            ["lastDay"] = cutoff.ToString("O"),
            ["dataRefreshedAt"] = refreshed.ToString("O"),
            ["createdAt"] = created.ToString("O"),
            ["replaces"] = replaces,
            ["files"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["rows"] = f.Rows, ["bytes"] = f.Bytes, ["sha256"] = f.Sha256 })]),
        }.ToJsonString(Readable) + "\n"));
        return files;
    }

    private static string Readme(int number, string label, DateOnly cutoff, DateTimeOffset refreshed, DateTimeOffset created, int? replaces, FrozenSet set)
    {
        static string Ist(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(5.5)).ToString("yyyy-MM-dd HH:mm 'IST'", CultureInfo.InvariantCulture);
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');
        Line($"TriageHub data freeze {number}: {label}");
        Line($"Generated demo data. No real patient is in these files.");
        Line($"");
        Line($"Made: {Ist(created)}, from the study data of {Ist(refreshed)}.");
        if (replaces is { } old)
        {
            Line($"Replaces freeze {old}. Use this one.");
        }

        Line($"Included: every visit up to {cutoff:yyyy-MM-dd} at {set.PerSite.Count} sites. Training visits are left out.");
        Line($"Visits: {set.Rows.Count} of {set.People} people ({string.Join(", ", set.PerSite.Select(s => $"{s.Key} {s.Value}"))}).");
        Line($"Data queries not closed yet: {set.OpenQueries}. Their values are the ones from the site's record.");
        Line($"");
        Line($"Files");
        Line($"  visits.csv           one row for each visit, first triage only");
        Line($"  data-queries.csv     each question to a site and its answer; closed answers are already in visits.csv");
        Line($"  data-dictionary.csv  what each column of visits.csv means, its unit and its codes");
        Line($"  manifest.json        rows, size and SHA-256 of each file");
        Line($"Text is UTF-8. An empty cell is a missing value.");
        Line($"");
        Line($"Privacy");
        Line($"  No name, phone, address, hospital number, birth date or staff name. Ids are random.");
        Line($"  Exact times are kept, because the study measures minutes. So the files are still personal data: do not share them.");
        Line($"  Age is in 5-year bands. {set.Hidden} visits have an empty age band, because fewer than {SmallGroup} people share that sex and age band.");
        Line($"");
        Line($"Values the checks still find (not corrected, no closed query)");
        foreach (var (check, count) in set.StillFound)
        {
            Line($"  {check}: {count}");
        }

        Line($"");
        Line($"To check a file: shasum -a 256 visits.csv, then compare with manifest.json.");
        return text.ToString();
    }

    private static async Task InsertAsync(RequestTransaction system, Guid id, int number, string label, DateOnly cutoff, DateTimeOffset refreshed, DateTimeOffset created,
        Guid? replaces, Guid person, FrozenSet set, List<FreezeFile> files, CancellationToken cancel)
    {
        static NpgsqlParameter Json(JsonNode node) => new() { Value = node.ToJsonString(), NpgsqlDbType = NpgsqlDbType.Jsonb };
        await using (var insert = system.CreateCommand("""
            insert into research.freeze (id, number, label, cutoff, criteria, counts, open_queries, previous_id, created_by, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)
            """, id, number, label, cutoff,
            Json(new JsonObject { ["lastDay"] = cutoff.ToString("O"), ["sites"] = "all", ["training"] = false, ["dataRefreshedAt"] = refreshed.ToString("O"), ["smallGroupUnder"] = SmallGroup }),
            Json(new JsonObject
            {
                ["visits"] = set.Rows.Count,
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
        IServiceScopeFactory scopes, IIdGenerator ids, TimeProvider time, CancellationToken cancel)
    {
        if (session.Refusal(connections) is { } refusal)
        {
            return refusal;
        }

        return await scopes.SystemWriteAsync(actor, async (system, audit) =>
        {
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

            if (FreezeFile.Open(file.Content, file.Sha256) is not { } bytes)
            {
                return Problems.Result(StatusCodes.Status500InternalServerError, "file_changed", "This file no longer matches its SHA-256. Do not use this freeze.");
            }

            await using (var log = system.CreateCommand("insert into research.download (id, freeze_id, file, staff_id, at) values ($1, $2, $3, $4, $5)",
                ids.NewId(), id, name, session.StaffId!.Value, time.GetUtcNow()))
            {
                await log.ExecuteNonQueryAsync(cancel);
            }

            await audit.WriteAsync([new AuditEntry("research.freeze.download", "research.freeze", id.ToString(), null, null, new JsonObject { ["file"] = name })], cancel);
            return TypedResults.File(bytes, "application/octet-stream", $"triagehub-freeze-{file.Number}-{name}");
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
