using System.Text.Json;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// The board's open arrivals (ADR 0018). An arrival has no <c>arrival_state</c> row until its first triage, <c>/seen</c> or
/// disposition, so "open" is every registered arrival of the site without a closed state: the open states, and the arrivals
/// in <c>arrival_without_state</c>, which triggers keep. Both are found by index, so a read costs what is open, not what the
/// hospital ever registered. Fail safe: an arrival is left out only when its state says <c>closed</c>.
/// Longest waiting first, then by id, so two reads of the same data never swap two patients.
/// </summary>
internal sealed class OpenArrivals(RequestTransaction transaction) : IOpenArrivals
{
    public async Task<IReadOnlyList<OpenArrival>> ListAsync(Guid siteId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = transaction.CreateCommand("""
            select a.id, s.current_zone, coalesce(s.stage, 'registered'),
                   coalesce(s.status, case when a.brought_dead_flag then 'awaiting_death_confirmation' else 'waiting' end),
                   s.next_retriage_due_at, s.current_zone_at, s.latest_triage_id,
                   t.id, t.inputs::text, t.validation_flags, t.confirmed_zone, t.server_zone, t.mismatch_flag,
                   s.first_doctor_at, s.responsible_doctor_id, t.triaged_by, t.triaged_by_role, d.kind, d.at,
                   coalesce(s.unanswered_calls, 0), s.last_called_at, d.doctor_id, coalesce(s.mlc_status, 'none'),
                   exists (select 1 from platform.sync_conflict c where c.arrival_id = a.id and c.site_id = a.site_id and c.kind = 'zone_conflict' and c.status = 'open'),
                   array_remove(array[t.suggested_zone, t.server_zone], null)
              from (select arrival_id from triage.arrival_state where site_id = $1 and status <> 'closed'
                    union
                    select arrival_id from triage.arrival_without_state where site_id = $1) o
              join registration.arrival a on a.id = o.arrival_id
              left join triage.arrival_state s on s.arrival_id = a.id
              left join triage.triage t on t.id = s.latest_triage_id
              left join triage.disposition d on d.arrival_id = a.id
             where a.site_id = $1
             order by a.arrived_at, a.id
            """, siteId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var open = new List<OpenArrival>();
        while (await reader.ReadAsync(cancellationToken))
        {
            DateTimeOffset? Time(int i) => reader.IsDBNull(i) ? null : reader.GetFieldValue<DateTimeOffset>(i);
            var (nextDue, zoneAt) = (Time(4), Time(5));
            var decision = reader.IsDBNull(17) ? null : new DecisionRef(reader.GetString(17), reader.GetFieldValue<DateTimeOffset>(18), reader.GetGuid(21));
            // As GET /board/retriage: the timer runs once there is a triage or a due time, and stops only at a death decision (ADR 0025 §5).
            DateTimeOffset? dueAt = (reader.IsDBNull(6) && nextDue is null) || DispositionEndpoints.IsDeath(decision?.Kind) ? null : RetriageTimer.EffectiveDue(nextDue, zoneAt);
            var timer = dueAt is { } due ? RetriageTimer.State(due, now) : "on_time";
            string? complaint = null;
            TriageAlertRef? alert = null;
            if (!reader.IsDBNull(7))
            {
                complaint = MainComplaint(reader.GetString(8));
                var confirmed = reader.GetString(10);
                var server = reader.IsDBNull(11) ? null : reader.GetString(11);
                var reasons = TriageEndpoints.AlertReasons(reader.GetBoolean(12), server, confirmed,
                    // A zone conflict alerts while it is open, whichever of its triages is the latest (ADR 0037).
                    [.. reader.GetFieldValue<string[]>(9).Where(f => f != ZoneConflicts.Kind), .. reader.GetBoolean(23) ? [ZoneConflicts.Kind] : Array.Empty<string>()]);
                alert = reasons.Length == 0 ? null : new TriageAlertRef(reader.GetGuid(7), reasons, confirmed, server);
            }

            open.Add(new OpenArrival(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2), reader.GetString(3),
                nextDue, timer, complaint, alert, Time(13), reader.IsDBNull(14) ? null : reader.GetGuid(14), dueAt,
                reader.IsDBNull(15) ? null : reader.GetGuid(15), reader.IsDBNull(16) ? null : reader.GetString(16), decision,
                reader.GetInt32(19), Time(20), LwbsEndpoints.PresumedLeft(reader.GetInt32(19)) && reader.IsDBNull(13),
                reader.GetString(22), reader.GetFieldValue<string[]>(24)));
        }

        return open;
    }

    /// <summary>The nurse's free-text complaint, else the first complaint ticked on the form (a G.O. field id).</summary>
    private static string? MainComplaint(string inputs)
    {
        using var document = JsonDocument.Parse(inputs);
        var root = document.RootElement;
        if (root.TryGetProperty("otherComplaint", out var other) && other.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(other.GetString()))
        {
            return other.GetString()!.Trim();
        }

        return root.TryGetProperty("complaints", out var ticked) && ticked.ValueKind == JsonValueKind.Array
            ? ticked.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()).FirstOrDefault()
            : null;
    }
}
