using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Research.Internal;

/// <summary>
/// S21 study results: the files that <c>analysis/</c> made, as they are. The application computes no statistics. The results name
/// their data freeze by the SHA-256 of its visits, so a freeze of this system is linked only when it holds the very same rows.
/// </summary>
internal static class ResultsEndpoints
{
    private static readonly JsonElement Results = Read("results.json");
    private static readonly JsonElement Method = Read("method.json");
    private static readonly string VisitsSha256 = Results.GetProperty("freeze").GetProperty("visitsSha256").GetString()!;

    internal sealed record FreezeLink(Guid Id, int Number, string Label);

    internal sealed record StudyResults(JsonElement Results, JsonElement Method, FreezeLink? Freeze);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/research/results", ReadAsync);
        api.MapGet("/research/results/report", (RequestSession session) => MayRead(session)
            ? TypedResults.File(Open("report.html"), "text/html", "triagehub-study-report.html")
            : Forbidden());
    }

    private static bool MayRead(RequestSession session) => session.IsResearcher() || (session.IsCentral && session.InRole("PI"));

    private static IResult Forbidden() =>
        Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The study results are for the principal investigator, the biostatistician and the data analyst");

    private static async Task<IResult> ReadAsync(RequestSession session, RequestActor actor, IServiceScopeFactory scopes, CancellationToken cancel) =>
        !MayRead(session)
            ? Forbidden()
            : TypedResults.Ok(new StudyResults(Results, Method, await scopes.SystemWriteAsync(actor, async (system, _) =>
            {
                await using var command = system.CreateCommand("""
                    select f.id, f.number, f.label from research.freeze f join research.freeze_file x on x.freeze_id = f.id
                     where x.name = 'visits.csv' and x.sha256 = $1 order by f.number desc limit 1
                    """, VisitsSha256);
                await using var reader = await command.ExecuteReaderAsync(cancel);
                return await reader.ReadAsync(cancel) ? new FreezeLink(reader.GetGuid(0), reader.GetInt32(1), reader.GetString(2)) : null;
            }, cancel)));

    private static JsonElement Read(string name)
    {
        using var stream = Open(name);
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }

    private static Stream Open(string name) => typeof(ResultsEndpoints).Assembly.GetManifestResourceStream($"results/{name}")!;
}
