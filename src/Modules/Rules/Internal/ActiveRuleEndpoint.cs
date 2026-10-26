using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Rules.Internal;

/// <summary>The version a device suggests from now (ADR 0007: devices refuse to suggest from an unknown version).</summary>
internal static class ActiveRuleEndpoint
{
    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/rules/active", async (HttpContext http, ICommandAuthor authors, RulesDbContext db, TimeProvider time, CancellationToken cancel) =>
    {
        if (authors.Resolve(http) is not { } author)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Site staff only");
        }

        if (await db.InEffectAsync(author.SiteId, time.GetUtcNow(), cancel) is not { } version)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "no_rule_version", "No rule version is in effect at this site");
        }

        var body = JsonNode.Parse(version.Definition)!.AsObject();
        body["ruleVersionId"] = version.Id;
        body["status"] = "published";
        return TypedResults.Ok(body);
    });
}
