using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>
/// S16 reports (ADR 0040): the inbox, one report, and two marks that a person sets, opened and forwarded. TriageHub sends
/// nothing itself. The manager sees the own hospital's reports; the coordinator and the PI see all, and the funder's.
/// </summary>
internal static class ReportEndpoints
{
    private static readonly string[] Kinds = [ReportPeriod.Daily, ReportPeriod.Weekly, ReportPeriod.Monthly, ReportPeriod.Funder];
    private static readonly string[] Recipients = ["dhs", "dme", "institution", "funder"];

    private const int MaxRows = 200;

    internal sealed record ForwardBody(string? Recipient);

    // The last revision of each period; an older one is reached from it. "Opened" is this person's own mark, "forwarded" anyone's.
    private const string ListRows = """
        select r.id, r.kind, s.code, r.period_from, r.period_to, r.revision, r.created_at,
               exists (select 1 from reporting.report_event e where e.report_id = r.id and e.kind = 'opened' and e.staff_id = $3),
               exists (select 1 from reporting.report_event e where e.report_id = r.id and e.kind = 'forwarded'),
               (select max(o.revision) from reporting.report o join reporting.report_event e on e.report_id = o.id and e.kind = 'forwarded'
                 where o.kind = r.kind and o.site_id is not distinct from r.site_id and o.period_from = r.period_from and o.revision < r.revision)
          from reporting.report r left join trial.site s on s.id = r.site_id
         where ($1::text is null or r.kind = $1)
           and not exists (select 1 from reporting.report n where n.kind = r.kind and n.site_id is not distinct from r.site_id
                              and n.period_from = r.period_from and n.revision > r.revision)
         order by r.period_to desc, array_position(array['funder', 'monthly', 'weekly', 'daily'], r.kind), s.code nulls first
         offset $4 limit $2
        """;

    private const string OneRow = """
        select r.kind, s.code, r.period_from, r.period_to, r.revision, r.created_at, r.content::text, r.sha256,
               encode(sha256(convert_to(r.content::text, 'UTF8')), 'hex') = r.sha256, r.site_id,
               (select coalesce(jsonb_agg(jsonb_build_object('id', o.id, 'revision', o.revision, 'createdAt', o.created_at) order by o.revision desc), '[]')
                  from reporting.report o where o.kind = r.kind and o.site_id is not distinct from r.site_id and o.period_from = r.period_from)::text
          from reporting.report r left join trial.site s on s.id = r.site_id where r.id = $1
        """;

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/reports", ListAsync);
        api.MapGet("/reports/{id:guid}", OneAsync);
        // Both marks count once per person, so repeating a request changes nothing.
        api.MapPost("/reports/{id:guid}/opened", (Guid id, RequestSession session, RequestTransaction transaction, RequestActor actor, IServiceScopeFactory scopes,
            TimeProvider time, CancellationToken cancel) => MarkAsync(id, "opened", null, session, transaction, actor, scopes, time, cancel)).AllowWithoutIdempotencyKey();
        api.MapPost("/reports/{id:guid}/forwarded", (Guid id, ForwardBody body, RequestSession session, RequestTransaction transaction, RequestActor actor,
            IServiceScopeFactory scopes, TimeProvider time, CancellationToken cancel) => Recipients.Contains(body.Recipient)
                ? MarkAsync(id, "forwarded", body.Recipient, session, transaction, actor, scopes, time, cancel)
                : Task.FromResult(Problems.Result(StatusCodes.Status400BadRequest, "invalid_recipient", "Forwarded to dhs, dme, institution or funder"))).AllowWithoutIdempotencyKey();
    }

    private static IResult? Refusal(RequestSession session) =>
        (!session.IsCentral && session.InRole("HospitalManager") && session.SiteId is not null) || (session.IsCentral && (session.InRole("Coordinator") || session.InRole("PI")))
            ? null : Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Reports are for the hospital's manager, the project coordinator and the PI");

    private static async Task<IResult> ListAsync(string? kind, int? skip, RequestSession session, RequestTransaction transaction, CancellationToken cancel)
    {
        if (Refusal(session) is { } refusal)
        {
            return refusal;
        }

        if ((kind is not null && !Kinds.Contains(kind)) || skip < 0)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_kind", "daily, weekly, monthly or funder, and skip from 0");
        }

        await using var command = transaction.CreateCommand(ListRows, kind, MaxRows + 1, session.StaffId!.Value, skip ?? 0);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        List<object> reports = [];
        while (await reader.ReadAsync(cancel))
        {
            reports.Add(new
            {
                id = reader.GetGuid(0),
                kind = reader.GetString(1),
                siteCode = reader.IsDBNull(2) ? null : reader.GetString(2),
                from = reader.GetFieldValue<DateOnly>(3),
                to = reader.GetFieldValue<DateOnly>(4),
                revision = reader.GetInt32(5),
                createdAt = reader.GetFieldValue<DateTimeOffset>(6),
                status = reader.GetBoolean(8) ? "forwarded" : reader.GetBoolean(7) ? "opened" : "new",
                forwardedRevision = reader.IsDBNull(9) ? (int?)null : reader.GetInt32(9),
            });
        }

        return TypedResults.Ok(new { more = reports.Count > MaxRows, reports = reports.Take(MaxRows) });
    }

    private static async Task<IResult> OneAsync(Guid id, RequestSession session, RequestTransaction transaction, CancellationToken cancel)
    {
        if (Refusal(session) is { } refusal)
        {
            return refusal;
        }

        List<object> events = [];
        await using (var command = transaction.CreateCommand("select kind, recipient, staff_name, at from reporting.report_event where report_id = $1 order by at, id", id))
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                events.Add(new { kind = reader.GetString(0), recipient = reader.IsDBNull(1) ? null : reader.GetString(1), person = reader.GetString(2), at = reader.GetFieldValue<DateTimeOffset>(3) });
            }
        }

        await using var one = transaction.CreateCommand(OneRow, id);
        await using var row = await one.ExecuteReaderAsync(cancel);
        if (!await row.ReadAsync(cancel))
        {
            return NotFound();
        }

        if (!row.GetBoolean(8))
        {
            return Problems.Result(StatusCodes.Status409Conflict, "report_changed", "The stored report does not match its hash, so it is not shown. Tell the system admin");
        }

        return TypedResults.Ok(new
        {
            id,
            kind = row.GetString(0),
            siteCode = row.IsDBNull(1) ? null : row.GetString(1),
            from = row.GetFieldValue<DateOnly>(2),
            to = row.GetFieldValue<DateOnly>(3),
            revision = row.GetInt32(4),
            createdAt = row.GetFieldValue<DateTimeOffset>(5),
            sha256 = row.GetString(7),
            content = JsonSerializer.Deserialize<JsonElement>(row.GetString(6)),
            revisions = JsonSerializer.Deserialize<JsonElement>(row.GetString(10)),
            events,
        });
    }

    /// <summary>The all-sites scope is read only (ADR 0006), so the mark is written as the system role, after this person's own scope has shown the report.</summary>
    private static async Task<IResult> MarkAsync(Guid id, string kind, string? recipient, RequestSession session, RequestTransaction transaction, RequestActor actor,
        IServiceScopeFactory scopes, TimeProvider time, CancellationToken cancel)
    {
        if (Refusal(session) is { } refusal)
        {
            return refusal;
        }

        Guid? siteId;
        await using (var command = transaction.CreateCommand("select site_id from reporting.report where id = $1", id))
        {
            var found = await command.ExecuteScalarAsync(cancel);
            if (found is null)
            {
                return NotFound();
            }

            // Only the funder's report has no site.
            siteId = found as Guid?;
        }

        if (recipient is not null && (recipient == "funder") != (siteId is null))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_recipient", "The progress report goes to the funder, a hospital's report never does");
        }

        await using var scope = scopes.CreateAsyncScope();
        var system = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await system.BeginSystemAsync(cancel);
        scope.ServiceProvider.GetRequiredService<RequestActor>().Set(session.StaffId!.Value, actor.Role ?? "", actor.DeviceId);
        await using (var insert = system.CreateCommand("""
            insert into reporting.report_event (report_id, site_id, kind, recipient, staff_id, staff_name, at)
            values ($1, $2::uuid, $3, $4::text, $5, $6, $7) on conflict do nothing
            """, id, siteId, kind, recipient, session.StaffId!.Value, session.DisplayName, time.GetUtcNow()))
        {
            if (await insert.ExecuteNonQueryAsync(cancel) > 0)
            {
                await scope.ServiceProvider.GetRequiredService<AuditWriter>().WriteAsync(
                    [new AuditEntry($"report.{kind}", "reporting.report", id.ToString(), siteId, null, recipient is null ? null : new JsonObject { ["recipient"] = recipient })], cancel);
            }
        }

        await system.CommitAsync(cancel);
        return TypedResults.NoContent();
    }

    private static IResult NotFound() => Problems.Result(StatusCodes.Status404NotFound, "not_found", "No report with this id");
}
