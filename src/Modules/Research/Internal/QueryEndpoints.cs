using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Research.Internal;

/// <summary>
/// Data queries (ADR 0033): the analyst asks a site about one record that a check found; the site answers with a code or a checked
/// value; the analyst closes it or sends it back. Every step is audited, an answer with the old and the new value.
/// </summary>
internal static class QueryEndpoints
{
    private const int MaxQuestion = 300;
    private const int MaxRows = 500;

    /// <summary>Office staff, who can look a visit up; nurses and doctors are not interrupted for research data.</summary>
    private static readonly string[] SiteRoles = ["DEO", "HospitalManager"];

    internal sealed record RaiseBody(Guid ResearchId, string? Check, string? Question);

    internal sealed record ReturnBody(string? Question);

    internal sealed record AnswerBody(string? Answer, string? Value);

    internal sealed record DataQuery(Guid Id, Guid SiteId, Guid ResearchId, string Check, string Field, string? OldValue, string Question, string Status,
        DateTimeOffset RaisedAt, string? Answer, string? NewValue, DateTimeOffset? AnsweredAt, DateTimeOffset? ClosedAt);

    /// <summary>
    /// What the site sees: what leads staff to the paper of that visit (the token and arrival time, or the number and day of a paper
    /// form), and the saved triage time when the question is about it.
    /// </summary>
    internal sealed record SiteQuery(DataQuery Query, string? Token, string? FormNo, DateOnly? Day, DateTimeOffset? ArrivedAt, DateTimeOffset? TriagedAt);

    private const string Columns =
        "q.id, q.site_id, q.research_id, q.check_code, q.field, q.old_value, q.question, q.status, q.raised_at, q.answer, q.new_value, q.answered_at, q.closed_at";

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/research/queries", ListAsync);
        api.MapPost("/research/queries", RaiseAsync).AllowWithoutIdempotencyKey();
        api.MapPost("/research/queries/{id:guid}/close", CloseAsync).AllowWithoutIdempotencyKey();
        api.MapPost("/research/queries/{id:guid}/return", ReturnAsync).AllowWithoutIdempotencyKey();
        api.MapGet("/research/site-queries", SiteListAsync);
        api.MapPost("/research/site-queries/{id:guid}/answer", AnswerAsync).AllowWithoutIdempotencyKey();
    }

    private static async Task<IResult> ListAsync(RequestSession session, RequestTransaction transaction, DatabaseConnections connections, AuditWriter audit,
        CancellationToken cancel)
    {
        if (session.Refusal(connections) is { } refusal)
        {
            return refusal;
        }

        var queries = await ReadAsync(transaction, "", "array_position(array['answered', 'open', 'closed'], q.status)", cancel);
        await audit.WriteAsync([Viewed(queries, null)], cancel);
        return TypedResults.Ok(new { queries });
    }

    private static async Task<IResult> RaiseAsync(RaiseBody body, RequestSession session, RequestActor actor, DatabaseConnections connections,
        IServiceScopeFactory scopes, IIdGenerator ids, TimeProvider time, CancellationToken cancel)
    {
        if (session.Refusal(connections) is { } refusal)
        {
            return refusal;
        }

        var question = (body.Question ?? "").Trim();
        if (Checks.Find(body.Check) is not { } check || question.Length is 0 or > MaxQuestion)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_query", "A check from the catalogue, and a question of 1 to 300 characters");
        }

        // Only a record the check finds now: the old value in the query is the one the copy holds, not one the browser sent.
        var record = await connections.ReadCopyAsync($"select v.site_id, {check.Value} from analytics.research_visit v where v.research_id = $1 and {check.Found}",
            r => (SiteId: r.GetGuid(0), Value: r.IsDBNull(1) ? null : r.GetString(1)), cancel, body.ResearchId);
        if (record.Count == 0)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "This check does not find this record. Refresh the list.");
        }

        var id = ids.NewId();
        string? form = null;
        var raised = await scopes.SystemWriteAsync(actor, async (system, audit) =>
        {
            // A paper form that waits (ADR 0045): the question would show the first entry to the person who must key the second one without
            // seeing it. One whose entries differ: an answer about the first entry would later override the settled one.
            await using (var paper = system.CreateCommand("""
                select f.status from paper.current_form f join research.pseudonym p on p.source_id = f.id where p.research_id = $1
                """, body.ResearchId))
            {
                form = await paper.ExecuteScalarAsync(cancel) as string;
            }

            if (form is "waiting" || form is "differs" && check.Code != Checks.EntriesDiffer)
            {
                return false;
            }

            await using var insert = system.CreateCommand("""
                insert into research.data_query (id, site_id, research_id, check_code, field, old_value, question, status, raised_by, raised_at, triage_id)
                values ($1, $2, $3, $4, $5, $6, $7, 'open', $8, $9,
                        case when $10 then research.first_triage($3, (select max(started_at) from research.refresh_run)) end)
                on conflict do nothing
                """, id, record[0].SiteId, body.ResearchId, check.Code, check.Field,
                new NpgsqlParameter { Value = (object?)record[0].Value ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
                question, session.StaffId!.Value, time.GetUtcNow(), check.Field is not ("phone_reason" or "arrived_at"));
            if (await insert.ExecuteNonQueryAsync(cancel) == 0)
            {
                return false;
            }

            await audit.WriteAsync([Entry("research.query.raise", id, record[0].SiteId, null, new JsonObject { ["check"] = check.Code, ["value"] = record[0].Value, ["question"] = question })], cancel);
            return true;
        }, cancel);
        return raised
            ? TypedResults.Created($"/api/v1/research/queries/{id}", new { id })
            : form is "waiting"
            ? Problems.Result(StatusCodes.Status409Conflict, "second_entry_waiting", "This paper form waits for its second entry. Ask when it is in.")
            : form is "differs" && check.Code != Checks.EntriesDiffer
            ? Problems.Result(StatusCodes.Status409Conflict, "entries_differ", "The two entries of this paper form differ. Ask the site to settle them first.")
            : Problems.Result(StatusCodes.Status409Conflict, "already_asked", "The site already has an unfinished query about this");
    }

    private static async Task<IResult> CloseAsync(Guid id, RequestSession session, RequestActor actor, DatabaseConnections connections, IServiceScopeFactory scopes,
        TimeProvider time, CancellationToken cancel)
    {
        // A refresh that runs now would write over the correction without having seen it.
        var refreshing = false;
        var result = await DecideAsync(id, "research.query.close", session, actor, connections, scopes, async system =>
        {
            await using var alone = system.CreateCommand(ReportingCopy.TryAlone);
            if (await alone.ExecuteScalarAsync(cancel) is not true)
            {
                refreshing = true;
                return null;
            }

            await using var close = system.CreateCommand("""
                update research.data_query set status = 'closed', closed_by = $2, closed_at = $3 where id = $1 and status = 'answered' returning site_id
                """, id, session.StaffId!.Value, time.GetUtcNow());
            var site = (Guid?)await close.ExecuteScalarAsync(cancel);
            if (site is not null)
            {
                await Corrections.ApplyAsync(system, cancel);
            }

            return site;
        }, cancel);
        return refreshing ? Problems.Result(StatusCodes.Status409Conflict, "copy_refreshing", "The reporting copy is being refreshed. Try again in a minute.") : result;
    }

    private static async Task<IResult> ReturnAsync(Guid id, ReturnBody body, RequestSession session, RequestActor actor, DatabaseConnections connections,
        IServiceScopeFactory scopes, CancellationToken cancel)
    {
        var question = (body.Question ?? "").Trim();
        if (session.IsResearcher() && question.Length is 0 or > MaxQuestion)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_query", "A question of 1 to 300 characters");
        }

        // The audit log keeps every question and answer; the query is open again with the new question.
        return await DecideAsync(id, "research.query.return", session, actor, connections, scopes, async system =>
        {
            await using var command = system.CreateCommand("""
                update research.data_query set status = 'open', question = $2, answer = null, new_value = null, answered_by = null, answered_at = null
                 where id = $1 and status = 'answered' returning site_id
                """, id, question);
            return (Guid?)await command.ExecuteScalarAsync(cancel);
        }, cancel, new JsonObject { ["question"] = question });
    }

    private static async Task<IResult> DecideAsync(Guid id, string action, RequestSession session, RequestActor actor, DatabaseConnections connections, IServiceScopeFactory scopes,
        Func<RequestTransaction, Task<Guid?>> change, CancellationToken cancel, JsonObject? after = null)
    {
        if (session.Refusal(connections) is { } refusal)
        {
            return refusal;
        }

        var done = await scopes.SystemWriteAsync(actor, async (system, audit) =>
        {
            if (await change(system) is not { } site)
            {
                return false;
            }

            await audit.WriteAsync([Entry(action, id, site, null, after)], cancel);
            return true;
        }, cancel);
        return done ? TypedResults.NoContent() : Problems.Result(StatusCodes.Status409Conflict, "not_answered", "Only an answered query can be closed or sent back");
    }

    private static async Task<IResult> SiteListAsync(RequestSession session, RequestTransaction transaction, RequestActor actor, IServiceScopeFactory scopes, AuditWriter audit,
        CancellationToken cancel)
    {
        if (!IsSiteStaff(session))
        {
            return SiteForbidden();
        }

        // Row-level security limits this to the site. The visit behind each query is found with the key, which only the system role reads.
        var queries = await ReadAsync(transaction, "where q.status <> 'closed'", "q.status = 'open' desc", cancel);
        var visits = queries.Count == 0 ? [] : await scopes.SystemWriteAsync(actor, async (system, _) =>
        {
            await using var command = system.CreateCommand("""
                select q.id, a.token, f.form_no, coalesce(a.token_day, f.day), coalesce(a.arrived_at, (f.content ->> 'arrivedAt')::timestamptz),
                       case when q.check_code in ('late_entry', 'triage_before_arrival') then coalesce(t.clinical_at, (f.content ->> 'examinedAt')::timestamptz) end
                  from research.data_query q
                  join research.pseudonym p on p.research_id = q.research_id
                  left join registration.arrival a on a.id = p.source_id
                  left join paper.current_form f on f.id = p.source_id
                  left join triage.triage t on t.site_id = a.site_id and t.id = q.triage_id
                 where q.id = any ($1) and coalesce(a.site_id, f.site_id) = $2
                """, queries.Select(q => q.Id).ToArray(), session.SiteId!.Value);
            await using var reader = await command.ExecuteReaderAsync(cancel);
            DateTimeOffset? Time(int i) => reader.IsDBNull(i) ? null : reader.GetFieldValue<DateTimeOffset>(i);
            var found = new Dictionary<Guid, (string? Token, string? FormNo, DateOnly Day, DateTimeOffset? ArrivedAt, DateTimeOffset? TriagedAt)>();
            while (await reader.ReadAsync(cancel))
            {
                found[reader.GetGuid(0)] = (reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.GetFieldValue<DateOnly>(3), Time(4), Time(5));
            }

            return found;
        }, cancel);
        await audit.WriteAsync([Viewed(queries, session.SiteId)], cancel);
        return TypedResults.Ok(new
        {
            queries = queries.Select(q => visits.TryGetValue(q.Id, out var v) ? new SiteQuery(q, v.Token, v.FormNo, v.Day, v.ArrivedAt, v.TriagedAt)
                : new SiteQuery(q, null, null, null, null, null)),
        });
    }

    private static async Task<IResult> AnswerAsync(Guid id, AnswerBody body, RequestSession session, RequestActor actor, RequestTransaction transaction,
        IServiceScopeFactory scopes, AuditWriter audit, TimeProvider time, CancellationToken cancel)
    {
        if (!IsSiteStaff(session))
        {
            return SiteForbidden();
        }

        var query = (await ReadAsync(transaction, "where q.id = $1", "q.id", cancel, id)).SingleOrDefault();
        if (query is null)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No data query with this id at this site");
        }

        if (Answers.Accept(query.Check, query.Field, body.Answer, body.Value, time.GetUtcNow()) is not { } accepted)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_answer", "This answer or value is not possible for this question");
        }

        if (accepted.NewValue is { } corrected && query.Field is ("arrived_at" or "triaged_at"))
        {
            var day = await scopes.SystemWriteAsync(actor, async (system, _) =>
            {
                await using var form = system.CreateCommand("""
                    select f.day from paper.current_form f join research.pseudonym p on p.source_id = f.id where p.research_id = $1 and f.site_id = $2
                    """, query.ResearchId, query.SiteId);
                return await form.ExecuteScalarAsync(cancel) as DateOnly?;
            }, cancel);
            if (day is { } written && !Answers.OnFormDay(query.Field, corrected, written))
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "invalid_answer", "This time does not belong to the date of the paper form");
            }
        }

        await using var update = transaction.CreateCommand("""
            update research.data_query set status = 'answered', answer = $2, new_value = $3, answered_by = $4, answered_at = $5 where id = $1 and status = 'open'
            """, id, accepted.Answer, new NpgsqlParameter { Value = (object?)accepted.NewValue ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
            session.StaffId!.Value, time.GetUtcNow());
        if (await update.ExecuteNonQueryAsync(cancel) == 0)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "not_open", "Someone has already answered this query");
        }

        await audit.WriteAsync([Entry("research.query.answer", id, query.SiteId, new JsonObject { ["field"] = query.Field, ["value"] = query.OldValue },
            new JsonObject { ["answer"] = accepted.Answer, ["value"] = accepted.NewValue })], cancel);
        return TypedResults.NoContent();
    }

    private static bool IsSiteStaff(RequestSession session) => !session.IsCentral && session.Roles.Any(SiteRoles.Contains);

    private static IResult SiteForbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The data entry operator and the hospital manager answer the data queries of their site");

    private static AuditEntry Viewed(List<DataQuery> queries, Guid? site) =>
        new("record.view", "research.data_query", null, site, null, new JsonObject { ["records"] = queries.Count });

    private static AuditEntry Entry(string action, Guid id, Guid site, JsonObject? before, JsonObject? after) => new(action, "research.data_query", id.ToString(), site, before, after);

    private static async Task<List<DataQuery>> ReadAsync(RequestTransaction transaction, string where, string first, CancellationToken cancel, params object?[] values)
    {
        await using var command = transaction.CreateCommand(
            $"select {Columns} from research.data_query q {where} order by {first}, q.raised_at desc, q.id limit {MaxRows}", values);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var rows = new List<DataQuery>();
        while (await reader.ReadAsync(cancel))
        {
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            DateTimeOffset? Time(int i) => reader.IsDBNull(i) ? null : reader.GetFieldValue<DateTimeOffset>(i);
            rows.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), Text(5), reader.GetString(6), reader.GetString(7),
                reader.GetFieldValue<DateTimeOffset>(8), Text(9), Text(10), Time(11), Time(12)));
        }

        return rows;
    }
}
