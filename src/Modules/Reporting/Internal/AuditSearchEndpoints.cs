using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>
/// The audit search of S10 (ADR 0046): who did what, over days, for the system admin (own hospital, or all) and the clinical
/// architect (all, by role and never by person). Rows say who, when, what and which fields, never a value. Each search is a row too.
/// </summary>
internal static class AuditSearchEndpoints
{
    public const int MaxRows = 200;
    public const int MaxDays = 31;
    private const int MaxPeople = 50;
    private static readonly TimeSpan Ist = new(5, 30, 0);

    /// <summary>The kinds of action to choose from. Every action in the code belongs to exactly one (tested).</summary>
    internal static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>
    {
        ["changed"] = @"^(insert|update|delete|paper\.(form_entered|second_entry|settled|same_content)|report\.forwarded|safety\.(comment|reviewing|closed|reopened)|patient\.(identity_linked|identity_unlinked|uhid_linked)|sync_conflict\.resolved|safety\.reported|handover\.approved)$",
        ["opened"] = @"^((record|timeline)\.view|report\.opened)$",
        ["searched"] = @"^(patient\.(search|exact_lookup)|timeline\.search|audit\.search)$",
        ["signed_in"] = @"^(session\.(sign_in|sign_out|lock|resume|pin_confirmed)|handover\.tool_token)$",
        ["refused"] = @"^session\.(sign_in_failed|pin_failed)$",
        ["setup"] = @"^(device|staff|site|trial|rules|research)\.",
    };

    private static readonly HashSet<string> Roles =
    [
        "DEO", "Nurse", "Doctor", "HospitalManager", "Admin", "ClinicalArchitect", "PI", "Coordinator", "FieldCoordinator", "Biostatistician", "Analyst",
    ];

    // Only people of the hospitals that the reader may see: the roles are isolated by site.
    private const string PeopleByName = """
        select s.id from identity.staff s
         where (s.display_name ilike $1 or s.user_name ilike $1) and exists (select 1 from identity.staff_role r where r.staff_id = s.id)
         limit $2
        """;

    private const string Names = "select s.id, s.display_name from identity.staff s where s.id = any($1) and exists (select 1 from identity.staff_role r where r.staff_id = s.id)";

    private const string Devices = "select d.id, d.label from identity.device d where d.id = any($1)";

    // The visit that a record belongs to, so that a row leads to its timeline.
    private const string Visits = """
        select asked.id, a.id, a.token, a.token_day
          from unnest($1::uuid[]) as asked(id)
          join registration.arrival a on a.id = coalesce(
                 (select x.arrival_id from triage.triage x where x.id = asked.id), (select x.arrival_id from triage.doctor_contact x where x.id = asked.id),
                 (select x.arrival_id from triage.doctor_assessment x where x.id = asked.id), (select x.arrival_id from triage.treatment_entry x where x.id = asked.id),
                 (select x.arrival_id from triage.mlc_event x where x.id = asked.id), (select x.arrival_id from triage.patient_call x where x.id = asked.id),
                 (select x.arrival_id from platform.sync_conflict x where x.id = asked.id), (select x.arrival_id from integration.ehealth_visit_summary x where x.id = asked.id), asked.id)
        """;

    private sealed record Row(Guid Id, DateTimeOffset At, Guid? DeviceId, Guid? SiteId, Guid? StaffId, string? Role, string Action, string Entity, Guid? RecordId, string[] Fields, bool Intact);

    private sealed record Visit(Guid ArrivalId, string Token, DateOnly Day);

    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/audit/search", SearchAsync);

    private static async Task<IResult> SearchAsync(DateOnly? from, DateOnly? to, string? site, string? kind, string? role, string? person, DateTimeOffset? before, Guid? beforeId,
        RequestSession session, RequestTransaction transaction, AuditWriter audit, CancellationToken cancel)
    {
        // The admin role counts where it was given: a hospital's admin with a central role of another kind is not an admin of all.
        var admin = session.IsCentral ? session.IsCentralAdmin : session.InRole("Admin");
        if (!admin && !(session.IsCentral && session.InRole("ClinicalArchitect")))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The audit search is for the system admin and the clinical architect");
        }

        (site, role, person) = (Trimmed(site)?.ToUpperInvariant(), Trimmed(role), Trimmed(person));
        if (person is not null && !admin)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only the system admin searches by person");
        }

        if (from is not { } first || to is not { } last || last < first || last.DayNumber - first.DayNumber >= MaxDays
            || (Trimmed(kind) is { } asked && !Kinds.ContainsKey(asked)) || first.Year < 2000 || last.Year > 2100 || (role is not null && !Roles.Contains(role)) || person is { Length: < 2 } || before is null != beforeId is null)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_search", $"Give a first and a last day, at most {MaxDays} days, and at least two letters of a name");
        }

        var codes = await CodesAsync(transaction, cancel);
        Guid? siteId = null;
        if (site is not null)
        {
            siteId = codes.FirstOrDefault(c => c.Value == site) is { Value: not null } known ? known.Key : null;
            if (siteId is null || (session.SiteId is { } own && !session.IsCentral && own != siteId))
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "invalid_search", "No hospital with this code that you may search");
            }
        }

        // Said to the database too, so that it uses the hospital's own index.
        siteId ??= session.IsCentral ? null : session.SiteId;
        var people = person is null ? null : await PeopleAsync(transaction, person, cancel);

        // The filters are in the log, the typed name is not: a person may type a patient's name by mistake (ADR 0011).
        await audit.WriteAsync([new AuditEntry("audit.search", "audit.audit_log", null, session.IsCentral ? null : session.SiteId, null, new JsonObject
        {
            ["from"] = first.ToString("yyyy-MM-dd", null),
            ["to"] = last.ToString("yyyy-MM-dd", null),
            ["site"] = site,
            ["kind"] = Trimmed(kind),
            ["role"] = role,
            ["older"] = before is not null,
            ["people"] = people is null ? null : new JsonArray([.. people.Take(MaxPeople).Select(p => (JsonNode)p.ToString())]),
        })], cancel);

        if (people is { Count: 0 })
        {
            return Problems.Result(StatusCodes.Status404NotFound, "no_person", "No member of staff with this name");
        }

        if (people is { Count: > MaxPeople })
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_search", "Too many people have this in their name. Type more of it");
        }

        var rows = await RowsAsync(transaction, first, last, siteId, people, role, Trimmed(kind) is { } k ? Kinds[k] : null, before, beforeId, cancel);
        var shown = rows.Take(MaxRows).ToList();
        var names = admin ? await NamesAsync(transaction, [.. shown.Select(r => r.StaffId).OfType<Guid>().Distinct()], cancel) : [];
        var devices = await PairsAsync(transaction.CreateCommand(Devices, shown.Select(r => r.DeviceId).OfType<Guid>().Distinct().ToArray()), cancel);
        var visits = await VisitsAsync(transaction, [.. shown.Select(r => r.RecordId).OfType<Guid>().Distinct()], cancel);

        return TypedResults.Ok(new
        {
            more = rows.Count > MaxRows,
            rows = shown.Select(r => new
            {
                id = r.Id,
                at = r.At,
                site = r.SiteId is { } s ? codes.GetValueOrDefault(s) : null,
                role = r.Role,
                person = r.StaffId is { } id ? names.GetValueOrDefault(id) : null,
                device = r.DeviceId is { } d ? devices.GetValueOrDefault(d) : null,
                action = r.Action,
                entity = r.Entity,
                fields = r.Fields,
                intact = r.Intact,
                visit = r.RecordId is { } record && visits.TryGetValue(record, out var v) ? new { arrivalId = v.ArrivalId, token = v.Token, day = v.Day } : null,
            }),
        });
    }

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static async Task<List<Row>> RowsAsync(RequestTransaction transaction, DateOnly first, DateOnly last, Guid? siteId, List<Guid>? people, string? role, string? pattern, DateTimeOffset? before, Guid? beforeId, CancellationToken cancel)
    {
        List<Row> rows = [];
        await using var command = transaction.CreateCommand(
            "select id, at, device_id, site_id, actor_id, role, action, entity, record_id, fields, intact from audit.search_rows($1, $2, $3::uuid, $4::uuid[], $5::text, $6::text, $7::timestamptz, $8::uuid, $9)",
            StartOf(first), StartOf(last.AddDays(1)), siteId, people?.ToArray(), role, pattern, before?.ToUniversalTime(), beforeId, MaxRows + 1);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            rows.Add(new(reader.GetGuid(0), reader.GetFieldValue<DateTimeOffset>(1), Id(2), Id(3), Id(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6),
                reader.GetString(7), Id(8), reader.IsDBNull(9) ? [] : reader.GetFieldValue<string[]>(9), reader.GetBoolean(10)));
        }

        return rows;

        Guid? Id(int i) => reader.IsDBNull(i) ? null : reader.GetGuid(i);
    }

    private static DateTimeOffset StartOf(DateOnly day) => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), Ist).ToUniversalTime();

    private static async Task<Dictionary<Guid, string>> CodesAsync(RequestTransaction transaction, CancellationToken cancel) =>
        await PairsAsync(transaction.CreateCommand("select id, code from trial.site"), cancel);

    private static async Task<Dictionary<Guid, string>> NamesAsync(RequestTransaction transaction, Guid[] ids, CancellationToken cancel) =>
        ids.Length == 0 ? [] : await PairsAsync(transaction.CreateCommand(Names, ids), cancel);

    private static async Task<Dictionary<Guid, string>> PairsAsync(Npgsql.NpgsqlCommand command, CancellationToken cancel)
    {
        Dictionary<Guid, string> all = [];
        await using (command)
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                all[reader.GetGuid(0)] = reader.GetString(1);
            }
        }

        return all;
    }

    private static async Task<List<Guid>> PeopleAsync(RequestTransaction transaction, string name, CancellationToken cancel)
    {
        // % and _ are letters here, not wildcards.
        var typed = name.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);
        List<Guid> ids = [];
        await using var command = transaction.CreateCommand(PeopleByName, $"%{typed}%", MaxPeople + 1);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private static async Task<Dictionary<Guid, Visit>> VisitsAsync(RequestTransaction transaction, Guid[] records, CancellationToken cancel)
    {
        Dictionary<Guid, Visit> visits = [];
        if (records.Length == 0)
        {
            return visits;
        }

        await using var command = transaction.CreateCommand(Visits, records);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            visits[reader.GetGuid(0)] = new(reader.GetGuid(1), reader.GetString(2), reader.GetFieldValue<DateOnly>(3));
        }

        return visits;
    }
}
