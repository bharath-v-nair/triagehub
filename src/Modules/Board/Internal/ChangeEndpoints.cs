using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Board.Internal;

/// <summary>
/// Catch-up by version (ADR 0010; review S4, hazard H18): staff read <c>GET /changes</c>, the paired display reads
/// <c>GET /display/changes</c> with its device credential alone. Each audience gets only its own typed rows, from its own
/// site (an explicit filter on top of row-level security). Too far behind, or ahead of the feed, is 410 and the client reloads.
/// </summary>
internal static class ChangeEndpoints
{
    private const int PageSize = 500;

    private sealed record Row(long Version, string Type, string Entity, string EntityId, string Payload);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/changes", StaffChangesAsync);
        api.MapGet("/display/changes", DisplayChangesAsync).AllowDisplay();
    }

    private static async Task<IResult> StaffChangesAsync(long since, RequestSession session, RequestTransaction transaction, CancellationToken cancel) =>
        await ReadAsync(transaction, session.SiteId!.Value, since, display: false, cancel) is not { } page ? Gone()
            : TypedResults.Ok(new { feedVersion = page.FeedVersion, changes = page.Rows.Select(r => Changes.ToStaff(r.Version, r.Type, r.Entity, r.EntityId, r.Payload)) });

    private static async Task<IResult> DisplayChangesAsync(long since, RequestSession session, RequestTransaction transaction, CancellationToken cancel)
    {
        if (!session.IsDisplay)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "display_only", "For the paired waiting-room display");
        }

        return await ReadAsync(transaction, session.SiteId!.Value, since, display: true, cancel) is not { } page ? Gone()
            : TypedResults.Ok(new { feedVersion = page.FeedVersion, changes = page.Rows.Select(r => Changes.ToDisplay(r.Version, r.Payload)) });
    }

    private static IResult Gone() => Problems.Result(StatusCodes.Status410Gone, "feed_gone", "Changes since that version are no longer kept: reload");

    /// <summary>
    /// The site's current version first, then this audience's rows up to it: a row committed in between is left for the next
    /// call, so nothing is skipped or sent twice. A full page reports its last version, and the client asks again from there.
    /// </summary>
    private static async Task<(long FeedVersion, List<Row> Rows)?> ReadAsync(RequestTransaction transaction, Guid siteId, long since, bool display, CancellationToken cancel)
    {
        long current;
        long? oldest;
        await using (var command = transaction.CreateCommand("""
            select coalesce((select version from platform.feed_version where site_id = $1), 0),
                   (select min(version) from platform.change_feed where site_id = $1)
            """, siteId))
        {
            await using var reader = await command.ExecuteReaderAsync(cancel);
            await reader.ReadAsync(cancel);
            current = reader.GetInt64(0);
            oldest = reader.IsDBNull(1) ? null : reader.GetInt64(1);
        }

        if (since < 0 || since > current || (since < current && (oldest is null || since < oldest - 1)))
        {
            return null;
        }

        var rows = new List<Row>();
        await using (var command = transaction.CreateCommand("""
            select version, type, entity, entity_id, change::text from platform.change_feed
             where site_id = $1 and version > $2 and version <= $3 and (type = $4) = $5
             order by version limit $6
            """, siteId, since, current, Changes.DisplayType, display, PageSize))
        {
            await using var reader = await command.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel))
            {
                rows.Add(new Row(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
            }
        }

        return (rows.Count == PageSize ? rows[^1].Version : current, rows);
    }
}
