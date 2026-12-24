using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>
/// S13 safety review (ADR 0041), for the clinical architect and the PI: the cases of all sites, what people wrote about them,
/// and the trend. A patient is a token and a day here, never a name. Nothing here changes a triage.
/// </summary>
internal static partial class SafetyEndpoints
{
    private const int MaxRows = 200;
    private const int MaxText = 1000;

    private static readonly string[] Kinds = ["red_lowered", "no_reason", "under_triage", "long_delay", "incident"];
    private static readonly string[] Statuses = ["open", "reviewing", "closed"];
    private static readonly string[] Findings = ["care_correct", "process", "training", "rule", "system", "record_wrong"];

    /// <param name="After">The last note this person saw, null when there was none: a note on an older view is refused, so two reviewers never cross.</param>
    internal sealed record NoteBody(string? Kind, string? Finding, string? Text, long? After);

    internal sealed record IncidentBody(Guid Id, string? SiteCode, string? Hazard, DateOnly? Day, string? Text);

    // The status is the last note that is not a comment.
    private const string CaseRows = """
        select * from (
          select c.id, c.kind, c.sign, s.code, c.occurred_at, c.facts::text, c.found_at, coalesce(
                   (select case n.kind when 'reopened' then 'open' else n.kind end from reporting.safety_note n
                     where n.case_id = c.id and n.kind <> 'comment' order by n.id desc limit 1), 'open') as status,
                 (select count(*)::int from reporting.safety_note n where n.case_id = c.id) as notes
            from reporting.safety_case c join trial.site s on s.id = c.site_id
        """;

    // Long delays are many and slow; without a kind they would bury the few signs that ask for a quick look.
    private const string ListRows = CaseRows + """
           where case when $1::text is null then c.kind <> 'long_delay' else c.kind = $1 end and ($2::text is null or s.code = $2)
             and ($5::uuid is null or (c.occurred_at, c.id) < (select b.occurred_at, b.id from reporting.safety_case b where b.id = $5))) r
         where ($3::text is null and r.status <> 'closed') or r.status = $3
         order by r.occurred_at desc, r.id desc limit $4
        """;

    private const string OneRow = CaseRows + " where c.id = $1) r";

    // Arrivals and cases, by the week they happened in: a big hospital has more cases,
    // and that alone says nothing. The first week shown is whole.
    private const string TrendRows = """
        with weeks as (select generate_series(date_trunc('week', $1 at time zone 'Asia/Kolkata') - make_interval(weeks => $2 - 1),
                                              date_trunc('week', $1 at time zone 'Asia/Kolkata'), interval '1 week') as week)
        select w.week::date, s.code,
               (select count(*)::int from registration.arrival a where a.site_id = s.id and not a.is_training
                   and a.arrived_at >= w.week at time zone 'Asia/Kolkata' and a.arrived_at < (w.week + interval '1 week') at time zone 'Asia/Kolkata'),
               (select count(*)::int from reporting.safety_case c where c.site_id = s.id and case when $3::text is null then c.kind <> 'long_delay' else c.kind = $3 end
                   and c.occurred_at >= w.week at time zone 'Asia/Kolkata' and c.occurred_at < (w.week + interval '1 week') at time zone 'Asia/Kolkata')
          from weeks w cross join trial.site s order by s.code, w.week
        """;

    private const string CountRows = """
        select c.kind, count(*)::int from reporting.safety_case c join trial.site s on s.id = c.site_id
         where ($1::text is null or s.code = $1) and coalesce((select n.kind from reporting.safety_note n where n.case_id = c.id and n.kind <> 'comment' order by n.id desc limit 1), 'open') <> 'closed'
         group by c.kind
        """;

    [GeneratedRegex("^H[1-9][0-9]?$")]
    private static partial Regex HazardNumber();

    public static void Map(IEndpointRouteBuilder api)
    {
        var safety = api.MapGroup("/safety");
        safety.MapGet("/trend", TrendAsync);
        safety.MapGet("/cases", ListAsync);
        safety.MapGet("/cases/{id:guid}", OneAsync);
        // The page makes the id of an incident, and a note names the note before it, so a repeat of either changes nothing.
        safety.MapPost("/cases", ReportAsync).AllowWithoutIdempotencyKey();
        safety.MapPost("/cases/{id:guid}/notes", NoteAsync).AllowWithoutIdempotencyKey();
    }

    private static IResult? Refusal(RequestSession session) => session.IsCentral && (session.InRole("ClinicalArchitect") || session.InRole("PI"))
        ? null : Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The safety review is for the clinical architect and the PI");

    private static IResult Invalid(string text) => Problems.Result(StatusCodes.Status400BadRequest, "invalid_safety_input", text);

    private static IResult NotFound() => Problems.Result(StatusCodes.Status404NotFound, "not_found", "No safety case with this id");

    private static async Task<IResult> TrendAsync(string? kind, string? site, RequestSession session, RequestTransaction transaction, TimeProvider time, CancellationToken cancel)
    {
        if (Refusal(session) is { } refusal)
        {
            return refusal;
        }

        if (kind is not null && !Kinds.Contains(kind))
        {
            return Invalid("No such kind of case");
        }

        List<(DateOnly Week, string Site, int Arrivals, int Cases)> rows = [];
        await using (var command = transaction.CreateCommand(TrendRows, time.GetUtcNow(), SafetyFinder.Weeks, kind))
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                rows.Add((reader.GetFieldValue<DateOnly>(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3)));
            }
        }

        var open = Kinds.ToDictionary(k => k, _ => 0);
        await using (var command = transaction.CreateCommand(CountRows, site))
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                open[reader.GetString(0)] = reader.GetInt32(1);
            }
        }

        return TypedResults.Ok(new
        {
            notClosed = open,
            weeks = rows.Select(r => r.Week).Distinct().Order(),
            sites = rows.GroupBy(r => r.Site).Select(g => new { code = g.Key, arrivals = g.Select(r => r.Arrivals), cases = g.Select(r => r.Cases) }),
        });
    }

    private static async Task<IResult> ListAsync(string? kind, string? site, string? status, Guid? after, RequestSession session, RequestTransaction transaction, CancellationToken cancel)
    {
        if (Refusal(session) is { } refusal)
        {
            return refusal;
        }

        if ((kind is not null && !Kinds.Contains(kind)) || (status is not null && !Statuses.Contains(status)))
        {
            return Invalid("No such kind or status");
        }

        List<object> cases = [];
        await using var command = transaction.CreateCommand(ListRows, kind, site, status, MaxRows + 1, after);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            cases.Add(Case(reader));
        }

        return TypedResults.Ok(new { more = cases.Count > MaxRows, cases = cases.Take(MaxRows) });
    }

    private static object Case(Npgsql.NpgsqlDataReader row) => new
    {
        id = row.GetGuid(0),
        kind = row.GetString(1),
        sign = row.GetString(2),
        siteCode = row.GetString(3),
        occurredAt = row.GetFieldValue<DateTimeOffset>(4),
        facts = JsonSerializer.Deserialize<JsonElement>(row.GetString(5)),
        foundAt = row.GetFieldValue<DateTimeOffset>(6),
        status = row.GetString(7),
        notes = row.GetInt32(8),
    };

    private static async Task<IResult> OneAsync(Guid id, RequestSession session, RequestTransaction transaction, AuditWriter audit, CancellationToken cancel)
    {
        if (Refusal(session) is { } refusal)
        {
            return refusal;
        }

        object found;
        await using (var command = transaction.CreateCommand(OneRow, id))
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            if (!await reader.ReadAsync(cancel))
            {
                return NotFound();
            }

            found = Case(reader);
        }

        List<object> notes = [];
        await using (var command = transaction.CreateCommand("select id, kind, finding, body, staff_name, at from reporting.safety_note where case_id = $1 order by id", id))
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                notes.Add(new
                {
                    id = reader.GetInt64(0),
                    kind = reader.GetString(1),
                    finding = reader.IsDBNull(2) ? null : reader.GetString(2),
                    text = reader.IsDBNull(3) ? null : reader.GetString(3),
                    person = reader.GetString(4),
                    at = reader.GetFieldValue<DateTimeOffset>(5),
                });
            }
        }

        await audit.WriteAsync([new AuditEntry("record.view", "reporting.safety_case", id.ToString(), null, null, null)], cancel);
        return TypedResults.Ok(new { @case = found, notes });
    }

    private static async Task<IResult> ReportAsync(IncidentBody body, RequestSession session, RequestActor actor, IServiceScopeFactory scopes, TimeProvider time, CancellationToken cancel)
    {
        if (Refusal(session) is { } refusal)
        {
            return refusal;
        }

        var now = time.GetUtcNow();
        var text = body.Text?.Trim();
        if (body.Id == Guid.Empty || body.Hazard is null || !HazardNumber().IsMatch(body.Hazard) || text is null or { Length: 0 or > MaxText }
            || body.Day is not { } day || day > ReportPeriod.DayOf(now) || day < ReportPeriod.DayOf(now).AddYears(-1))
        {
            return Invalid($"An incident needs a hospital, a hazard number, a day in the last year and what happened, in up to {MaxText} characters");
        }

        return await WriteAsync(scopes, session, actor, async (system, audit) =>
        {
            await using var insert = system.CreateCommand("""
                insert into reporting.safety_case (id, site_id, kind, sign, source_id, occurred_at, found_at, facts)
                select $1, s.id, 'incident', 'reported', $1, $3, $4, jsonb_build_object('hazard', $5::text) from trial.site s where s.code = $2
                on conflict do nothing returning site_id
                """, body.Id, body.SiteCode, ReportPeriod.StartOf(day).ToUniversalTime(), now, body.Hazard);
            if (await insert.ExecuteScalarAsync(cancel) is not Guid site)
            {
                await using var there = system.CreateCommand("select exists (select 1 from reporting.safety_case where id = $1 and sign = 'reported')", body.Id);
                return await there.ExecuteScalarAsync(cancel) is true ? TypedResults.NoContent() : Invalid("No hospital with this code");
            }

            await AddAsync(system, body.Id, site, new("comment", null, text, null), session, now, cancel);
            await audit.WriteAsync([new AuditEntry("safety.reported", "reporting.safety_case", body.Id.ToString(), site, null, null)], cancel);
            return TypedResults.NoContent();
        }, cancel);
    }

    private static async Task<IResult> NoteAsync(Guid id, NoteBody body, RequestSession session, RequestActor actor, IServiceScopeFactory scopes, TimeProvider time, CancellationToken cancel)
    {
        if (Refusal(session) is { } refusal)
        {
            return refusal;
        }

        var note = body with { Text = string.IsNullOrWhiteSpace(body.Text) ? null : body.Text.Trim() };
        if (note.Kind is not ("comment" or "reviewing" or "closed" or "reopened") || note.Text?.Length > MaxText || (note.Text is null && note.Kind != "reviewing")
            || (note.Kind == "closed" ? !Findings.Contains(note.Finding) : note.Finding is not null))
        {
            return Invalid($"A note needs text of up to {MaxText} characters; closing needs a finding too");
        }

        return await WriteAsync(scopes, session, actor, async (system, audit) =>
        {
            // One writer at a time for each case, so the check of the last note holds until the commit.
            await using (var alone = system.CreateCommand("select pg_advisory_xact_lock(hashtextextended($1, 0))", $"safety:{id}"))
            {
                await alone.ExecuteNonQueryAsync(cancel);
            }

            Guid site;
            string status;
            long? last;
            await using (var command = system.CreateCommand("""
                select c.site_id, coalesce((select n.kind from reporting.safety_note n where n.case_id = c.id and n.kind <> 'comment' order by n.id desc limit 1), 'open'),
                       (select max(n.id) from reporting.safety_note n where n.case_id = c.id)
                  from reporting.safety_case c where c.id = $1
                """, id))
            await using (var reader = await command.ExecuteReaderAsync(cancel))
            {
                if (!await reader.ReadAsync(cancel))
                {
                    return NotFound();
                }

                (site, status, last) = (reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt64(2));
            }

            if (last != note.After)
            {
                return Problems.Result(StatusCodes.Status409Conflict, "case_changed", "Someone wrote about this case since you opened it. Read that first");
            }

            var allowed = note.Kind switch { "comment" => true, "reviewing" => status is "open" or "reopened", "closed" => status != "closed", _ => status == "closed" };
            if (!allowed)
            {
                return Problems.Result(StatusCodes.Status409Conflict, "wrong_status", "This step does not fit the status of the case");
            }

            await AddAsync(system, id, site, note, session, time.GetUtcNow(), cancel);
            await audit.WriteAsync([new AuditEntry($"safety.{note.Kind}", "reporting.safety_case", id.ToString(), site, null, null)], cancel);
            return TypedResults.NoContent();
        }, cancel);
    }

    private static async Task AddAsync(RequestTransaction system, Guid caseId, Guid site, NoteBody note, RequestSession session, DateTimeOffset now, CancellationToken cancel)
    {
        await using var insert = system.CreateCommand("""
            insert into reporting.safety_note (case_id, site_id, kind, finding, body, staff_id, staff_name, at) values ($1, $2, $3, $4::text, $5::text, $6, $7, $8)
            """, caseId, site, note.Kind, note.Finding, note.Text, session.StaffId!.Value, session.DisplayName, now);
        await insert.ExecuteNonQueryAsync(cancel);
    }

    /// <summary>The all-sites scope is read only (ADR 0006), so a write is a short transaction of its own as the system role, after the role check.</summary>
    private static async Task<IResult> WriteAsync(IServiceScopeFactory scopes, RequestSession session, RequestActor actor,
        Func<RequestTransaction, AuditWriter, Task<IResult>> work, CancellationToken cancel)
    {
        await using var scope = scopes.CreateAsyncScope();
        var system = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await system.BeginSystemAsync(cancel);
        scope.ServiceProvider.GetRequiredService<RequestActor>().Set(session.StaffId!.Value, actor.Role ?? "", actor.DeviceId);
        var result = await work(system, scope.ServiceProvider.GetRequiredService<AuditWriter>());
        await system.CommitAsync(cancel);
        return result;
    }
}
