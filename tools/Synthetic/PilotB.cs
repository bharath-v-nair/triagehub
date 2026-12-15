using System.Text.Json.Nodes;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Synthetic;

/// <summary>A dated event of the simulated pilot, with the arrivals that show it (none when the data model cannot).</summary>
public sealed record PilotIncident(string Kind, DateTimeOffset From, DateTimeOffset To, string Detail, Guid[] ArrivalIds);

/// <param name="Protocol">The protocol assistant's ledger rows, weeks 10-12 (ADR 0031).</param>
public sealed record PilotBData(SyntheticArrival[] Arrivals, PilotIncident[] Incidents, IReadOnlyList<ProtocolQuestionRow> Protocol);

/// <summary>
/// Simulated pilot B (ADR 0030): GMC Thiruvananthapuram ED (S01), Mon 3 Aug - Fri 30 Oct 2026. Every arrival comes from the
/// casualty register; weeks 5-8 have a keyed-in sample of paper forms, weeks 9-13 app triages in the live shifts. Weekly
/// counts (coverage, incomplete vitals, range warnings, duplicates) are allocated exactly and timing is scaled to the
/// week's median, so the measures read the chapter 1 numbers; the rows themselves stay seeded and rule-consistent.
/// </summary>
public sealed class PilotB(Parameters parameters, ulong seed)
{
    public const string PaperFlag = "paper_keyed";
    public const string RegisterFlag = "register_import";
    public const string LateFlag = "late_entry";
    public const string TimeMissingFlag = "triage_time_missing";
    public const string DuplicateFlag = "possible_duplicate";
    public const string RangeFlag = "range_warning";
    public const string ConflictFlag = "sync_conflict";
    public const string ReasonMissingFlag = "override_reason_missing";
    public const string RedLoweredFlag = "red_lowered_without_doctor";
    public const int Site = 1;
    public const int Nurses = 10;

    public static readonly DateOnly Start = new(2026, 8, 3);
    public static readonly string[] Vitals = ["respiratoryRate", "spo2", "heartRate", "systolicBp", "temperatureC"];
    public static readonly string[] OutageKinds = ["wifi_outage", "power_cut"];

    private static readonly DateOnly BackfillDay = new(2026, 10, 21);
    private const int BackfillCount = 31;
    private const string LateReason = "Entered late: triaged on paper during the night rush";

    private readonly VitalsPool _pool = new(seed, 6);
    private readonly Generator _people = new(parameters, new VitalsPool(seed, 1), seed);
    private readonly List<PilotIncident> _incidents = [];
    private readonly Dictionary<string, RuleEvaluation> _evaluations = new(StringComparer.Ordinal);

    public static int Week(DateOnly day) => (day.DayNumber - Start.DayNumber) / 7 + 1;

    public static int Week(DateTimeOffset at) => Week(DateOnly.FromDateTime(at.ToOffset(Generator.Ist).DateTime));

    /// <summary>Whether the app was live at <paramref name="at"/>: wk 9 day shift, wk 10-11 day + evening, wk 12-13 all 24 h.</summary>
    public static bool Live(Parameters parameters, DateTimeOffset at) => Live(LiveShifts(parameters), at);

    public static bool Live(double[] liveShifts, DateTimeOffset at) =>
        Doctors.ShiftAt(at) is var shift && Week(shift.Start) is >= 9 and var week && shift.Shift < liveShifts[week - 9];

    /// <summary>Shifts live in each app week 9-13 (1 day, 2 day + evening, 3 all 24 h).</summary>
    public static double[] LiveShifts(Parameters parameters) => parameters.Numbers("pilotB", "appLiveShifts");

    public static Guid Nurse(int k) => Guid.Parse($"01930000-0008-7000-8000-{k:000000000000}");

    /// <summary>The triage nurses of the shift holding <paramref name="at"/>: three by day and evening, two at night.</summary>
    public static Guid[] OnShift(DateTimeOffset at)
    {
        var (shift, start) = Doctors.ShiftAt(at);
        var n = DateOnly.FromDateTime(start.DateTime).DayNumber * 3 + shift;
        return [.. Enumerable.Range(0, shift == 2 ? 2 : 3).Select(j => Nurse((n * 3 + j) % Nurses + 1))];
    }

    public PilotBData Generate()
    {
        _incidents.Clear();
        var weeks = Enumerable.Range(1, 13).Select(w => (Week: w, Drafts: Days(w))).ToArray();
        foreach (var (week, drafts) in weeks)
        {
            if (week is >= 5 and <= 8)
            {
                Paper(week, drafts);
            }
            else if (week >= 9)
            {
                App(week, drafts);
            }
        }

        var all = weeks.SelectMany(w => w.Drafts).ToList();
        foreach (var (week, drafts) in weeks.Where(w => w.Week >= 5))
        {
            Timing(week, drafts.Where(d => d.Paper || d.App).ToList());
        }

        Incidents(all);
        var arrivals = all.GroupBy(d => DateOnly.FromDateTime(d.ArrivedAt.DateTime))
            .SelectMany(day => day.OrderBy(d => d.ArrivedAt).ThenBy(d => d.Id).Select((d, i) => Finish(d, i + 1)))
            .OrderBy(a => a.ArrivedAt).ThenBy(a => a.Id)
            .ToArray();
        return new(arrivals, [.. _incidents.OrderBy(i => i.From)], ProtocolLedger.Rows(seed));
    }

    private List<Draft> Days(int week)
    {
        var days = week == 13 ? 5 : 7;
        var counts = Split((int)parameters.Numbers("pilotB", "arrivalsPerWeek")[week - 1], parameters.Numbers("pilotB", "dayOfWeek")[..days]);
        var hours = parameters.Numbers("hourWeights");
        var drafts = new List<Draft>();
        for (var i = 0; i < days; i++)
        {
            var day = Start.AddDays((week - 1) * 7 + i);
            var rng = Rng.For(seed, $"pilotB:{day:yyyy-MM-dd}");
            var midnight = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), Generator.Ist);
            for (var k = 0; k < counts[i]; k++)
            {
                // The night rush of 21 Oct: 31 extra patients between 02:00 and 06:00, within the day's count.
                var at = day == BackfillDay && k < BackfillCount
                    ? midnight.AddHours(2).AddSeconds(rng.Between(0, 4 * 3600 - 1))
                    : midnight.AddHours(Hour(hours, rng)).AddSeconds(rng.Between(0, 3599));
                var (patient, pregnant) = _people.NewPatient(at, false, rng);
                drafts.Add(new Draft
                {
                    Id = rng.NewId(at),
                    ArrivedAt = at,
                    Patient = patient,
                    Pregnant = pregnant,
                    Zone = rng.Weighted(parameters.Mix("zoneSplit")),
                    Mode = rng.Weighted(parameters.Mix("modeOfArrival")),
                });
            }
        }

        return drafts;
    }

    private void Paper(int week, List<Draft> drafts)
    {
        var rng = Rng.For(seed, $"pilotB:week{week}");
        var keyed = Take(drafts, Share(drafts.Count, parameters.Numbers("pilotB", "paperKeyedShare")[week - 5]), rng);
        foreach (var d in keyed)
        {
            d.Paper = true;
            d.Rounded = rng.Chance(parameters.Number("pilotB", "paperTimeRounded"));
            d.TimeMissing = rng.Chance(parameters.Number("pilotB", "paperTimeMissing"));
        }

        var blanks = parameters.Mix("pilotB", "paperMissing");
        foreach (var d in Take(keyed, Share(keyed.Count, 1 - parameters.Number("pilotB", "paperComplete")), rng))
        {
            var missing = blanks.Where(b => rng.Chance(b.Weight)).Select(b => b.Key).ToArray();
            d.Missing = missing.Length > 0 ? missing : ["respiratoryRate"];
        }
    }

    private void App(int week, List<Draft> drafts)
    {
        var i = week - 9;
        var rng = Rng.For(seed, $"pilotB:week{week}");
        double Target(string name) => parameters.Numbers("pilotB", name)[i];
        var shifts = LiveShifts(parameters);
        var live = drafts.Where(d => Live(shifts, d.ArrivedAt)).ToList();
        var night = live.Where(d => Doctors.ShiftAt(d.ArrivedAt).Shift == 2).ToList();
        var backfill = Take(night.Where(d => DateOnly.FromDateTime(d.ArrivedAt.DateTime) == BackfillDay && d.ArrivedAt.Hour is >= 2 and < 6).ToList(), BackfillCount, rng);
        var nightApp = backfill.Concat(Take(night.Except(backfill).ToList(), Share(night.Count, Target("nightCoverage")) - backfill.Count, rng)).ToList();
        var app = nightApp.Concat(Take(live.Except(night).ToList(), Share(live.Count, Target("coverage")) - nightApp.Count, rng)).ToList();
        app.ForEach(d => d.App = true);

        var entry = new DateTimeOffset(BackfillDay.ToDateTime(new TimeOnly(6, 0)), Generator.Ist);
        foreach (var (d, j) in backfill.OrderBy(d => d.ArrivedAt).Select((d, j) => (d, j)))
        {
            // Entered at 06:00 from the paper sheet; the app had no "Triaged at" field yet, so the time is the entry time.
            (d.Late, d.Remark, d.Clinical) = (true, LateReason + "; triage time unknown", entry.AddSeconds(75 * j));
        }

        var fixedFrom = entry.AddDays(1).AddHours(2);
        foreach (var d in Take(nightApp.Where(d => d.ArrivedAt >= fixedFrom).ToList(), Share(nightApp.Count(d => d.ArrivedAt >= fixedFrom), parameters.Number("pilotB", "nightLateShare")), rng))
        {
            // From 22 Oct the nurse sets "Triaged at" back and gives the reason.
            (d.Late, d.Remark, d.EnteredAfter) = (true, LateReason, TimeSpan.FromMinutes(rng.Between(30, 180)));
        }

        foreach (var d in Take(app, Share(app.Count, 1 - Target("appComplete")), rng))
        {
            d.Missing = [rng.Weighted(parameters.Mix("pilotB", "paperMissing"))];
        }

        Take(app.Where(d => d.Missing.Length == 0).ToList(), (int)Target("rangeWarnings"), rng).ForEach(d => d.Range = true);
        foreach (var original in Take(app, Share(app.Count, Target("duplicateShare")), rng))
        {
            drafts.Add(Duplicate(original, rng.Chance(parameters.Number("pilotB", "unknownDuplicateShare")), rng));
        }
    }

    /// <summary>A second record of the same person: the first was "Unknown" until the family gave the name, or the name was spelt another way.</summary>
    private static Draft Duplicate(Draft original, bool unknown, Rng rng)
    {
        var at = original.ArrivedAt.AddMinutes(rng.Between(20, 120));
        var endOfDay = new DateTimeOffset(original.ArrivedAt.Date.AddDays(1).AddSeconds(-1), Generator.Ist);
        at = at > endOfDay ? endOfDay : at;
        var p = original.Patient;
        var named = p with { Id = rng.NewId(at), Uhid = null, CreatedAt = at };
        if (unknown || p.Name is null)
        {
            var years = p.BirthDate is { } born ? at.Year - born.Year : p.AgeEstimateYears!.Value;
            original.Patient = p with
            {
                Name = null,
                BirthDate = null,
                AgeEstimateYears = Math.Max(1, years),
                Phone = null,
                Address = null,
                Uhid = null,
                IsUnknown = true,
                IdentifyingMarks = "Synthetic: no documents, brought without bystanders",
            };
            named = p.Name is null ? named with { Name = Generator.Name(p.Sex, rng), IsUnknown = false, IdentifyingMarks = null } : named;
        }
        else
        {
            var parts = p.Name.Replace(" (syn)", "", StringComparison.Ordinal).Split(' ');
            named = named with { Name = $"{parts[^1]} {parts[0]} (syn)" };
        }

        return new Draft { Id = rng.NewId(at), ArrivedAt = at, Patient = named, Zone = original.Zone, Mode = "walk_in", Original = original };
    }

    /// <summary>Door-to-triage, scaled so the week's measured median is its target; Red patients are triaged sooner.</summary>
    private void Timing(int week, List<Draft> triaged)
    {
        var rng = Rng.For(seed, $"pilotB:timing{week}");
        var target = week <= 8 ? parameters.Number("pilotB", "paperTriageMinutes") : parameters.Numbers("pilotB", "appTriageMinutes")[week - 9];
        var factors = triaged.ToDictionary(d => d, d => rng.LogNormal(1, parameters.Number("pilotB", "triageSpread")) * (d.Zone == "red" ? 0.6 : 1));
        var measured = triaged.Where(d => !d.Late && !d.TimeMissing).Select(d => factors[d]).Order().ToArray();
        var scale = target / measured[measured.Length / 2];
        foreach (var d in triaged.Where(d => d.Clinical is null))
        {
            var at = d.ArrivedAt.AddMinutes(Math.Max(0.5, factors[d] * scale));
            d.Clinical = d.TimeMissing ? d.ArrivedAt : d.Paper ? AsWritten(at, d.Rounded ? 5 : 1, d.ArrivedAt) : Trim(at);
        }
    }

    private void Incidents(List<Draft> all)
    {
        DateTimeOffset At(int month, int day, int hour, int minute) => new(2026, month, day, hour, minute, 0, Generator.Ist);
        List<Draft> AppIn(DateTimeOffset from, DateTimeOffset to) =>
            [.. all.Where(d => d.App && !d.Late && d.Clinical >= from && d.Clinical < to).OrderBy(d => d.Clinical).ThenBy(d => d.Id)];
        void Add(string kind, DateTimeOffset from, DateTimeOffset to, string detail, IEnumerable<Draft> drafts) =>
            _incidents.Add(new(kind, from, to, "Simulated pilot: " + detail, [.. drafts.Select(d => d.Id)]));

        // Mon 28 Sep: the night nurse's PIN stays signed in; the day nurses triage a Red and a Green patient within a minute.
        var handover = AppIn(At(9, 28, 8, 0), At(9, 28, 8, 30));
        var nightNurse = OnShift(At(9, 28, 7, 0))[0];
        handover.ForEach(d => d.Nurse = nightNurse);
        var pair = handover.Where(d => d.Missing.Length == 0).Take(2).ToArray();
        (pair[0].Zone, pair[1].Zone) = ("red", "green");
        (pair[0].Clinical, pair[1].Clinical) = (pair[1].Clinical, pair[1].Clinical!.Value.AddSeconds(40));
        Add("shared_pin", pair[0].Clinical!.Value, pair[1].Clinical!.Value, "one nurse's PIN triages Red and Green within 60 s at handover", pair);
        Add("double_entry_complaint", At(9, 29, 10, 0), At(9, 29, 10, 0), "senior nurse: the paper form must still be filled (no rows)", []);

        // Thu 1 Oct: the Red-zone access point fails; the tablets queue 23 records, one of which conflicts with the desk.
        var (wifiFrom, wifiTo) = (At(10, 1, 11, 20), At(10, 1, 13, 25));
        var queued = AppIn(wifiFrom, wifiTo).Take(23).ToList();
        foreach (var (d, j) in queued.Select((d, j) => (d, j)))
        {
            (d.Offline, d.Received) = (true, wifiTo.AddSeconds(20 + 9 * j));
        }

        var conflict = queued.First(d => d.Missing.Length == 0 && !d.Range);
        (conflict.Conflict, conflict.Zone) = (true, "red");
        Add("wifi_outage", wifiFrom, wifiTo, "Red-zone access point down 2 h 05 min; 23 records queued, 1 sync conflict kept the more urgent zone", queued);

        // Weeks 10 and 11 (assumption, so the dashboard's one outage a week holds): short Wi-Fi drops, tablets queue.
        Outage("wifi_outage", At(10, 7, 10, 15), At(10, 7, 10, 33), "access point restarted, 18 min; tablets queued", AppIn, Add);
        Outage("wifi_outage", At(10, 13, 17, 20), At(10, 13, 17, 31), "Wi-Fi drop at the triage desk, 11 min; tablets queued", AppIn, Add);

        // Tue 6 Oct: an unconscious man is "Unknown male", then his family gives his name at the desk: a second record.
        var unknown = AppIn(At(10, 6, 19, 0), At(10, 6, 19, 40)).First(d => d.Original is null && !all.Any(x => x.Original == d) && d.Missing.Length == 0);
        var named = Rng.For(seed, "pilotB:unknown-duplicate");
        (unknown.Mode, unknown.Zone, unknown.Pregnant) = ("ambulance", "red", false);
        unknown.Patient = unknown.Patient with { Sex = "male", Name = unknown.Patient.Name is null ? null : Generator.Name("male", named) };
        var second = Duplicate(unknown, true, named);
        all.Add(second);
        Add("unknown_duplicate", unknown.ArrivedAt, second.ArrivedAt, "\"Unknown male\" and a named record for the same patient", [unknown, second]);
        Add("print_form", At(10, 6, 8, 0), At(10, 6, 8, 0), "\"Print G.O. form\" goes live; hand-writing ends (no rows)", []);

        // Fri 9 Oct: SpO2 typed as 9; the range check warns and the nurse corrects it to 96.
        var typo = all.First(d => d.Range && d.Zone != "red" && d.ArrivedAt.Date == new DateTime(2026, 10, 9) && d.ArrivedAt.Hour >= 8);
        typo.Spo2 = 96;
        Add("range_warning", typo.Clinical!.Value, typo.Clinical.Value, "SpO2 typed 9, warning shown, corrected to 96", [typo]);
        Add("ai2_refusal", At(10, 14, 11, 0), At(10, 14, 11, 0), "protocol assistant refuses a drug-dose question (no rows here; AI ledger)", []);
        Add("ai_rate_limit", At(10, 17, 10, 30), At(10, 17, 10, 35), "AI provider 429; assistant off 5 min; triage unaffected (no rows here; AI ledger)", []);
        Add("night_backfill", At(10, 21, 2, 0), At(10, 21, 6, 0), "31 paper-triaged night patients entered at 06:00, flagged late entry", all.Where(d => d.Late && d.Clinical!.Value.Date == BackfillDay.ToDateTime(TimeOnly.MinValue)));

        // Thu 22 Oct: power cut; the desk computer goes off (its half-done draft is lost and entered again), tablets queue.
        var (cutFrom, cutTo) = (At(10, 22, 15, 40), At(10, 22, 15, 54));
        // The desk draft lost in the cut: the first app triage in the window, or the nearest one after it moved into it.
        var lost = AppIn(cutFrom, cutTo).FirstOrDefault() ?? AppIn(cutTo, cutTo.AddHours(2))[0];
        lost.Clinical = cutTo.AddMinutes(3);
        Outage("power_cut", cutFrom, cutTo, "14 min; desk draft lost and re-entered, tablets on battery queued", AppIn, (k, f, t, s, _) => Add(k, f, t, s, [lost]));
    }

    private static void Outage(string kind, DateTimeOffset from, DateTimeOffset to, string detail,
        Func<DateTimeOffset, DateTimeOffset, List<Draft>> appIn, Action<string, DateTimeOffset, DateTimeOffset, string, IEnumerable<Draft>> add)
    {
        var queued = appIn(from, to);
        queued.ForEach(d => (d.Offline, d.Received) = (true, to.AddSeconds(15 + 11 * queued.IndexOf(d))));
        add(kind, from, to, detail, queued);
    }

    private SyntheticArrival Finish(Draft d, int token)
    {
        var rng = Rng.For(seed, $"pilotB:finish:{d.Id}");
        var p = d.Patient;
        var day = DateOnly.FromDateTime(d.ArrivedAt.DateTime);
        var months = p.BirthDate is { } born ? (day.Year - born.Year) * 12 + day.Month - born.Month - (day.Day < born.Day ? 1 : 0) : p.AgeEstimateYears!.Value * 12;
        var triage = d.Paper || d.App ? Triage(d, months, d.Zone, d.Clinical!.Value, rng) : null;
        var superseded = d.Conflict ? new[] { Triage(d, months, "yellow", d.Clinical!.Value.AddMinutes(2), rng, desk: true) } : [];
        var zone = triage?.Confirmed ?? d.Zone;
        var spread = parameters.Number("spread");
        var seen = Trim((triage?.ClinicalAt ?? d.ArrivedAt.AddMinutes(5)).AddMinutes(Math.Max(1, rng.LogNormal(parameters.Number("doctorWaitMinutes", zone), spread))));
        var leave = Trim(d.ArrivedAt.AddMinutes(rng.LogNormal(parameters.Number("lengthOfStayMinutes", zone), spread)));
        leave = leave > seen ? leave : seen.AddMinutes(rng.Between(5, 30));
        var disposition = new SyntheticDisposition(rng.Weighted(parameters.Mix("dispositionMix", zone)), leave, Doctors.For(Site, leave, d.Id));
        string[] flags = d.Original is not null ? [DuplicateFlag] : d.App ? [] : [RegisterFlag];
        var minor = months < 216;
        return new(d.Id, Site, p, true, token, day, d.ArrivedAt, d.Mode, false,
            p.Phone is null ? (p.IsUnknown ? "not_known" : rng.Pick(new[] { "no_phone", "refused", "not_known" })) : null,
            p.Address is null ? "not_known" : null,
            minor ? Generator.Name(rng.Chance(0.5) ? "female" : "male", rng) : null, minor ? rng.Pick(new[] { "mother", "father" }) : null,
            flags, Week(day) <= 8 ? "control" : "triagehub", triage, seen, disposition)
        { SupersededTriages = superseded };
    }

    private SyntheticTriage Triage(Draft d, int months, string zone, DateTimeOffset clinical, Rng rng, bool desk = false)
    {
        var band = months switch { < 12 => AgeBand.Infant, < 72 => AgeBand.Child1To5, < 156 => AgeBand.Child6To12, < 216 => AgeBand.Teen, _ => AgeBand.Adult };
        var inputs = JsonNode.Parse(_pool.Pick(band, d.Pregnant ? "pregnant" : d.Patient.Sex, zone, InputPath.Normal, rng).Inputs)!.AsObject();
        if (d.Spo2 is { } spo2)
        {
            inputs["spo2"] = spo2;
        }

        var flags = new List<string>();
        foreach (var vital in desk ? Array.Empty<string>() : d.Missing)
        {
            inputs.Remove(vital);
            if (vital == "temperatureC" && d.Paper)
            {
                flags.Add("temperature_missing");
            }
            else if (vital == "temperatureC")
            {
                // The app records "not measured"; a blank on paper is just blank.
                inputs["temperatureNotMeasured"] = true;
            }
        }

        // As in the main generator, the result is the pool entry's (with the same vitals left out), evaluated once per
        // distinct inputs: the patient's own age stays inside the entry's band and the temperature drives no zone rule.
        var key = inputs.ToJsonString();
        if (!_evaluations.TryGetValue(key, out var result))
        {
            _evaluations[key] = result = VitalsPool.RuleEvaluator.Evaluate(VitalsPool.RuleVersionJson, key);
        }

        inputs["ageMonths"] = months;
        if (desk || !d.Missing.Contains("temperatureC"))
        {
            inputs["temperatureC"] = Math.Round(36.4 + rng.NextDouble() * (zone == "green" ? 1.6 : 2.6), 1);
        }

        var json = inputs.ToJsonString();
        var (confirmed, reason) = d.Paper ? (zone, result.Suggestion == zone ? null : "Paper form: zone as written by the triage nurse")
            : result.Suggestion == "incomplete" ? ("yellow", "Inputs incomplete: kept in Yellow until re-checked")
            : (result.Suggestion, (string?)null);
        // ADR 0023: a paper zone below the suggestion is a lowering with no reason code. It is kept as written (the
        // historical fact) and stored the way the app stores a missing reason: code "other", flagged; a Red lowered by a
        // nurse also keeps the board at Red.
        var lowered = d.Paper && Rank(confirmed) < Rank(result.Suggestion);
        if (lowered)
        {
            flags.Add(ReasonMissingFlag);
            if (result.Suggestion == "red")
            {
                flags.Add(RedLoweredFlag);
            }
        }

        flags.AddRange(new[] { (d.Paper, PaperFlag), (d.TimeMissing, TimeMissingFlag), (d.Late && !desk, LateFlag), (d.Range && !desk, RangeFlag), (d.Conflict, ConflictFlag) }
            .Where(f => f.Item1).Select(f => f.Item2));
        var performed = desk ? clinical : clinical + (d.EnteredAfter ?? TimeSpan.Zero);
        var received = d.Paper ? clinical.AddDays(rng.Between(2, 9)).AddMinutes(rng.Between(0, 300))
            : !desk && d.Received is { } r ? r : performed.AddSeconds(rng.Between(2, 20));
        return new(rng.NewId(performed), performed, received, d.Nurse ?? rng.Pick(OnShift(clinical)), json, [.. flags], result.Suggestion,
            result.FiredRules, confirmed, reason, result.Json, d.Offline && !desk, d.Missing.Length > 0 && !desk ? InputPath.MissingInput : InputPath.Normal)
        {
            ClinicalAt = clinical,
            Remark = desk ? null : d.Remark,
            Seq = d.Conflict && !desk ? 2 : 1,
            OverrideReasonCode = lowered ? "other" : null,
            OverrideNote = lowered ? reason : null,
        };
    }

    /// <summary>Urgency rank as ADR 0023 counts it: "incomplete" is Yellow.</summary>
    public static int Rank(string zone) => zone switch { "red" => 3, "green" => 1, _ => 2 };

    private static int Hour(double[] weights, Rng rng)
    {
        var x = rng.NextDouble() * weights.Sum();
        for (var h = 0; h < 23; h++)
        {
            if ((x -= weights[h]) < 0)
            {
                return h;
            }
        }

        return 23;
    }

    /// <summary>Splits a total over weights by largest remainder, so the parts add up exactly.</summary>
    private static int[] Split(int total, double[] weights)
    {
        var raw = weights.Select(w => total * w / weights.Sum()).ToArray();
        var parts = raw.Select(r => (int)r).ToArray();
        foreach (var i in raw.Select((r, i) => (r - parts[i], i)).OrderByDescending(x => x.Item1).Take(total - parts.Sum()).Select(x => x.i))
        {
            parts[i]++;
        }

        return parts;
    }

    private static int Share(int count, double share) => (int)Math.Round(count * share, MidpointRounding.AwayFromZero);

    /// <summary>Exactly <paramref name="n"/> items in a seeded random order (Fisher-Yates).</summary>
    private static List<Draft> Take(List<Draft> items, int n, Rng rng)
    {
        var copy = items.ToArray();
        for (var i = copy.Length - 1; i > 0; i--)
        {
            var j = rng.Between(0, i);
            (copy[i], copy[j]) = (copy[j], copy[i]);
        }

        return [.. copy.Take(Math.Max(0, n))];
    }

    /// <summary>A paper time as written: to the nearest minute (or 5 minutes), never before the OP ticket.</summary>
    private static DateTimeOffset AsWritten(DateTimeOffset at, int minutes, DateTimeOffset notBefore)
    {
        var step = TimeSpan.FromMinutes(minutes).Ticks;
        var rounded = new DateTimeOffset((at.Ticks + step / 2) / step * step, at.Offset);
        return rounded > notBefore ? rounded : rounded.AddTicks(step);
    }

    private static DateTimeOffset Trim(DateTimeOffset t) => new(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, t.Offset);

    private sealed class Draft
    {
        public required Guid Id { get; init; }

        public required DateTimeOffset ArrivedAt { get; init; }

        public required SyntheticPatient Patient { get; set; }

        public bool Pregnant { get; set; }

        public required string Zone { get; set; }

        public required string Mode { get; set; }

        /// <summary>For a duplicate record: the first record of the same person.</summary>
        public Draft? Original { get; init; }

        public bool Paper { get; set; }

        public bool App { get; set; }

        public bool Late { get; set; }

        public bool TimeMissing { get; set; }

        public bool Rounded { get; set; }

        public bool Offline { get; set; }

        public bool Range { get; set; }

        public bool Conflict { get; set; }

        public string[] Missing { get; set; } = [];

        public DateTimeOffset? Clinical { get; set; }

        public TimeSpan? EnteredAfter { get; set; }

        public DateTimeOffset? Received { get; set; }

        public Guid? Nurse { get; set; }

        public string? Remark { get; set; }

        public int? Spo2 { get; set; }
    }
}
