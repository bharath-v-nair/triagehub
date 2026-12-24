using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Integration.Contracts;

namespace TriageHub.Modules.Registration.Internal;

/// <summary>
/// Patient search (ADR 0015 B9). A partial name, UHID or phone finds only patients with an arrival at the user's site (row-level
/// security does the filtering). A patient of another site comes back only on an exact UHID or exact full phone, through
/// the one security-definer function, masked. The eHealth directory adds its own matches, with a timeout.
/// Every search writes one audit row and every exact lookup one more; neither holds the query text.
/// </summary>
internal static class SearchEndpoint
{
    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/patients/search", SearchAsync).AllowWithoutIdempotencyKey(); // reads only

    /// <param name="Q">A name, UHID or phone. In the body, so no address, history or proxy log ever holds it (ASVS 14.2.1).</param>
    internal sealed record SearchBody(string? Q);

    private static async Task<IResult> SearchAsync(
        SearchBody body, HttpContext http, RequestTransaction transaction, RegistrationDbContext db, ICommandAuthor authors, IPatientDirectory directory,
        IConfiguration configuration, TimeProvider time, AuditWriter audit, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(ArrivalEndpoints.FrontRoles))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Not allowed");
        }

        var query = body.Q?.Trim() ?? "";
        if (query.Length < 3 || query.Length > 100)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "Search needs 3 to 100 characters");
        }

        var today = Identity.IstDay(time.GetUtcNow());
        var items = new List<object>();
        var seen = new HashSet<Guid>();
        var uhids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var digits = new string(query.Where(char.IsDigit).ToArray());
        await using (var command = transaction.CreateCommand("""
            select id, uhid, name, sex, birth_date, age_estimate_years from registration.patient
             where name ilike $1 escape '\' or uhid ilike $2 escape '\'
                or ($3 <> '' and regexp_replace(coalesce(phone, ''), '\D', '', 'g') like $4)
             order by name limit 20
            """, $"%{Like(query)}%", $"{Like(query)}%", digits.Length >= 4 ? digits : "", $"%{digits}%"))
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                var patient = new Patient
                {
                    Id = reader.GetGuid(0),
                    Uhid = reader.IsDBNull(1) ? null : reader.GetString(1),
                    Name = reader.IsDBNull(2) ? null : reader.GetString(2),
                    Sex = reader.GetString(3),
                    BirthDate = reader.IsDBNull(4) ? null : DateOnly.FromDateTime(reader.GetDateTime(4)),
                    AgeEstimateYears = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                };
                seen.Add(patient.Id);
                if (patient.Uhid is not null)
                {
                    uhids.Add(patient.Uhid);
                }

                items.Add(new { patientId = (Guid?)patient.Id, uhid = patient.Uhid, name = patient.Name, sex = patient.Sex, ageYears = (int?)Identity.AgeYears(patient, today), source = "local", masked = false });
            }
        }

        var audits = new List<AuditEntry>();
        var exactCount = 0;
        if (Identity.LooksExact(query))
        {
            var matches = (await Identity.ExactAsync(transaction, query, Identity.Phone10(query), cancel)).Where(m => !seen.Contains(m.Id)).ToList();
            exactCount = matches.Count;
            items.AddRange(matches.Select(m => new { patientId = (Guid?)m.Id, uhid = (string?)null, name = m.Initials, sex = m.Sex, ageYears = (int?)null, ageBand = m.AgeBand, source = "local", masked = true }));
            audits.AddRange(Identity.ExactLookupRows(author.SiteId, matches));
        }

        var available = true;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(configuration.GetValue("Directory:TimeoutMs", 2000));
            foreach (var match in await directory.SearchAsync(query, timeout.Token))
            {
                if (uhids.Add(match.Uhid))
                {
                    items.Add(new { patientId = (Guid?)null, uhid = (string?)match.Uhid, name = match.Name, sex = match.Sex, ageYears = (int?)match.AgeYears, phone = match.Phone, source = "ehealth", masked = false });
                }
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            available = false;
        }

        audits.Insert(0, new AuditEntry("patient.search", "registration.patient", null, author.SiteId, null,
            new JsonObject { ["kind"] = exactCount > 0 || Identity.LooksExact(query) ? "exact" : "partial", ["matches"] = items.Count, ["directoryAvailable"] = available }));
        await audit.WriteAsync(audits, cancel);
        return TypedResults.Ok(new { items, directoryAvailable = available });
    }

    private static string Like(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
