using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Research.Internal;

/// <summary>
/// S14 data quality (ADR 0033): what each check finds by site and week, and the records behind a number. Read as the read-only
/// role, so an answer can hold only what the reporting copy holds. Counts of data faults are exact; opening records is audited.
/// </summary>
internal static class QualityEndpoints
{
    public const int PageSize = 100;

    internal sealed record CheckInfo(string Code, string Kind, string Field);

    internal sealed record SiteCode(Guid SiteId, string Code);

    internal sealed record WeekTotal(Guid SiteId, DateOnly WeekStart, long Visits, long Triaged);

    internal sealed record WeekCount(string Check, Guid SiteId, DateOnly WeekStart, long Count);

    internal sealed record Finding(Guid ResearchId, Guid SiteId, DateOnly Day, DateTimeOffset? ArrivedAt, string? Value);

    private static readonly string CountsSql = $"""
        select c.code, v.site_id, v.week_start, count(*)
          from analytics.research_visit v
          cross join lateral (values {string.Join(", ", Checks.All.Select(c => $"('{c.Code}', {c.Found})"))}) c (code, hit)
         where c.hit
         group by 1, 2, 3
         order by 1, 2, 3
        """;

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/research/quality", CountsAsync);
        api.MapGet("/research/quality/findings", FindingsAsync);
    }

    private static async Task<IResult> CountsAsync(RequestSession session, RequestTransaction transaction, ReportingCopy copy, DatabaseConnections connections,
        CancellationToken cancel)
    {
        if (session.Refusal(connections) is { } refusal)
        {
            return refusal;
        }

        var sites = new List<SiteCode>();
        await using (var command = transaction.CreateCommand("select id, code from trial.site order by code"))
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                sites.Add(new(reader.GetGuid(0), reader.GetString(1)));
            }
        }

        // Read first: if a refresh ends in between, the time shown is too old, never too new.
        var refreshedAt = (await copy.LastAsync(cancel))?.FinishedAt;
        var (totals, counts) = await connections.ReadCopyAsync(async snapshot => (
            await snapshot.RowsAsync(
                "select site_id, week_start, count(*), count(*) filter (where triage_count > 0) from analytics.research_visit group by 1, 2 order by 1, 2",
                r => new WeekTotal(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetInt64(2), r.GetInt64(3)), cancel),
            await snapshot.RowsAsync(CountsSql,
                r => new WeekCount(r.GetString(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetInt64(3)), cancel)), cancel);
        return TypedResults.Ok(new
        {
            refreshedAt,
            sites,
            checks = Checks.All.Select(c => new CheckInfo(c.Code, c.Kind, c.Field)),
            totals,
            counts,
        });
    }

    private static async Task<IResult> FindingsAsync(string? check, Guid? siteId, DateOnly? week, int? page, RequestSession session,
        DatabaseConnections connections, AuditWriter audit, CancellationToken cancel)
    {
        if (session.Refusal(connections) is { } refusal)
        {
            return refusal;
        }

        if (Checks.Find(check) is not { } found || page is < 1 or > 100_000)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_query", "A check from the catalogue, and a page from 1");
        }

        var number = page ?? 1;
        var where = $"where {found.Found} and ($1 is null or v.site_id = $1) and ($2 is null or v.week_start = $2)";
        object[] Filters() =>
        [
            new NpgsqlParameter { Value = (object?)siteId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid },
            new NpgsqlParameter { Value = (object?)week ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Date },
        ];
        var (total, findings) = await connections.ReadCopyAsync(async snapshot => (
            (await snapshot.RowsAsync($"select count(*) from analytics.research_visit v {where}", r => r.GetInt64(0), cancel, Filters()))[0],
            await snapshot.RowsAsync($"""
                select v.research_id, v.site_id, v.day, v.arrived_at, {found.Value} from analytics.research_visit v {where}
                 order by v.day desc, v.arrived_at desc nulls last, v.research_id limit {PageSize} offset $3
                """, r => new Finding(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3), r.IsDBNull(4) ? null : r.GetString(4)),
                cancel, [.. Filters(), (long)(number - 1) * PageSize])), cancel);

        await audit.WriteAsync([new AuditEntry("record.view", "research.finding", null, siteId, null,
            new JsonObject { ["check"] = found.Code, ["week"] = week?.ToString("O"), ["records"] = findings.Count })], cancel);
        return TypedResults.Ok(new { total, page = number, findings });
    }
}
