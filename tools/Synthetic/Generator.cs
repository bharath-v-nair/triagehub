using System.Globalization;
using System.Text.Json.Nodes;

namespace TriageHub.Synthetic;

/// <summary>
/// The seeded generator (ADR 0008): arrivals per site and hour from the labelled parameters, rule-consistent triages,
/// the stepped-wedge trial effect, fail-safe input paths and planted errors. Same seed, parameters and window → the same
/// arrivals, byte for byte. Arrivals stream out so the 2-year dataset never sits in memory.
/// </summary>
public sealed class Generator(Parameters parameters, VitalsPool pool, ulong seed)
{
    public static readonly TimeSpan Ist = new(5, 30, 0);

    // Fictional names: common Malayali given names with an initial, always marked "(syn)" so no row looks like a real person.
    private static readonly string[] MaleNames = ["Anil", "Arun", "Biju", "Gopan", "Hari", "Jithin", "Manoj", "Nikhil", "Pradeep", "Rahul", "Sajeev", "Shaji", "Suresh", "Vinod"];
    private static readonly string[] FemaleNames = ["Anjali", "Anu", "Asha", "Aswathy", "Bindu", "Deepa", "Divya", "Lekha", "Meera", "Nisha", "Remya", "Reshma", "Sindhu", "Sreeja"];
    private static readonly string[] Districts = ["Thiruvananthapuram", "Kollam", "Pathanamthitta", "Alappuzha", "Kottayam", "Idukki", "Ernakulam", "Thrissur", "Palakkad", "Malappuram", "Kozhikode", "Wayanad", "Kannur", "Kasaragod"];
    private static readonly string[] SkipReasons = ["no_phone", "refused", "not_known"];
    private static readonly string[] JudgementNotes = ["Settled after analgesia", "Pain eased at rest", "Comfortable, walking unaided"];
    private static readonly string[] OtherNotes = ["Seen in OP this morning, review only", "Dressing change only"];
    private static readonly string[] ErrorKinds = ["temperature_missing", "impossible_vital", "late_entry", "phone_skip_reason_missing", "override_reason_missing"];

    private readonly Dictionary<int, List<SyntheticPatient>> _known = [];

    public List<PlantedError> Manifest { get; } = [];

    /// <summary>The window a profile covers: whole IST days ending on its end date, or the last hours before <paramref name="now"/>.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) Window(Profile profile, DateTimeOffset now)
    {
        if (profile.StartDate is { } start)
        {
            return (new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), Ist), new DateTimeOffset(now.ToOffset(Ist).Date, Ist));
        }

        if (profile.Days is { } days)
        {
            var end = new DateTimeOffset(profile.EndDate!.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), Ist);
            return (end.AddDays(-days), end);
        }

        var to = new DateTimeOffset(now.ToOffset(Ist).DateTime.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute)), Ist);
        return (to.AddHours(-profile.Hours!.Value), to);
    }

    /// <param name="asOf">Events after this time are left out (the arrival is still open); the window's end by default. The live
    /// feed passes <see cref="DateTimeOffset.MaxValue"/> to play every stay to its end.</param>
    public IEnumerable<SyntheticArrival> Arrivals(Profile profile, DateTimeOffset now, DateTimeOffset? asOf = null)
    {
        var (from, to) = Window(profile, now);
        var cutOff = asOf ?? to;
        var sites = parameters.Sites.Take(profile.Sites ?? int.MaxValue).ToArray();
        var weights = parameters.Numbers("hourWeights");
        // The study data is loaded beside the live demo data: its own streams, or the two would share patients' UHIDs and arrival ids.
        var stream = profile.StartDate is null ? "" : "study:";
        for (var n = 1; n <= sites.Length; n++)
        {
            var tokens = new Dictionary<DateOnly, int>();
            for (var hour = new DateTimeOffset(from.Year, from.Month, from.Day, from.Hour, 0, 0, Ist); hour < to; hour = hour.AddHours(1))
            {
                var (start, end) = (hour < from ? from : hour, hour.AddHours(1) > to ? to : hour.AddHours(1));
                var sunday = hour.DayOfWeek == DayOfWeek.Sunday ? parameters.Number("sundayFactor") : 1;
                var expected = sites[n - 1].PerDay * profile.Scale * sunday * weights[hour.Hour] / weights.Sum() * (end - start).TotalHours;
                var rng = Rng.For(seed, FormattableString.Invariant($"{stream}S{n:00}:{start:yyyy-MM-ddTHH:mm}"));
                var times = Enumerable.Range(0, rng.Poisson(expected))
                    .Select(_ => start.AddSeconds(Math.Floor(rng.NextDouble() * (end - start).TotalSeconds)))
                    .Order()
                    .ToArray();
                foreach (var arrivedAt in times)
                {
                    var day = DateOnly.FromDateTime(arrivedAt.DateTime);
                    tokens[day] = tokens.GetValueOrDefault(day) + 1;
                    var arrival = Arrival(n, tokens[day], day, arrivedAt, cutOff, rng);
                    yield return arrival;
                    if (profile.StartDate is not null && Duplicate(arrival) is { } duplicate)
                    {
                        tokens[day]++;
                        yield return duplicate;
                    }
                }
            }
        }
    }

    /// <summary>
    /// The same person registered again by mistake a few minutes later: never triaged, closed later as left. Planted in the
    /// study profile only (a live board would show an extra waiting patient), from its own stream so no other draw moves.
    /// </summary>
    private SyntheticArrival? Duplicate(SyntheticArrival first)
    {
        var rng = Rng.For(seed, $"duplicate:{first.Id}");
        if (!rng.Chance(parameters.Number("plantedErrors", "duplicate_registration")) || first.BroughtDead)
        {
            return null;
        }

        var at = first.ArrivedAt.AddMinutes(rng.Between(2, 20));
        var id = rng.NewId(at);
        Manifest.Add(new("duplicate_registration", id, null, "same person registered again within 30 minutes"));
        return first with
        {
            Id = id,
            NewPatient = false,
            TokenNo = first.TokenNo + 1,
            ArrivedAt = at,
            Flags = [],
            Triage = null,
            FirstDoctorAt = null,
            PhoneSkipReason = first.PhoneSkipReason ?? (first.Patient.Phone is null ? "not_known" : null),
            Disposition = new("absconded", at.AddMinutes(rng.Between(30, 120)), Doctors.For(first.SiteNo, at, id)),
        };
    }

    private SyntheticArrival Arrival(int site, int token, DateOnly day, DateTimeOffset arrivedAt, DateTimeOffset asOf, Rng rng)
    {
        var id = rng.NewId(arrivedAt);
        var mode = rng.Weighted(parameters.Mix("modeOfArrival"));
        var broughtDead = rng.Chance(parameters.Number("broughtDeadShare"));
        var planted = ErrorKinds.FirstOrDefault(kind => rng.Chance(parameters.Number("plantedErrors", kind)));
        var known = _known.TryGetValue(site, out var list) ? list : _known[site] = [];
        var returning = known.Count > 0 && !broughtDead && rng.Chance(parameters.Number("returningPatientShare"));
        var (patient, pregnant) = returning ? (rng.Pick(known), false) : NewPatient(arrivedAt, broughtDead, rng);
        if (planted == "phone_skip_reason_missing" && !returning)
        {
            patient = patient with { Phone = null };
        }

        if (!returning && patient.Uhid is not null)
        {
            known.Add(patient);
            if (known.Count > 5000)
            {
                known.RemoveAt(0);
            }
        }

        string? phoneSkip = null;
        var flags = new List<string>();
        if (patient.Phone is null)
        {
            if (planted == "phone_skip_reason_missing" && !returning && !patient.IsUnknown)
            {
                flags.Add("phone_skip_reason_missing");
                Manifest.Add(new(planted, id, null, "phone blank with no skip reason"));
            }
            else
            {
                phoneSkip = patient.IsUnknown ? "not_known" : rng.Pick(SkipReasons);
            }
        }

        var months = patient.BirthDate is { } born ? (day.Year - born.Year) * 12 + day.Month - born.Month - (day.Day < born.Day ? 1 : 0) : patient.AgeEstimateYears!.Value * 12;
        var minor = months < 216;
        var siteMode = arrivedAt < SwitchDate(site) ? "control" : "triagehub";
        var triage = broughtDead ? null : Triage(site, id, arrivedAt, asOf, months, patient.Sex, pregnant, siteMode, planted, rng);
        DateTimeOffset? seen = null;
        SyntheticDisposition? disposition = null;
        if (broughtDead)
        {
            var at = arrivedAt.AddMinutes(rng.Between(10, 30));
            if (at <= asOf)
            {
                (seen, disposition) = (at, new SyntheticDisposition("brought_dead", at, Doctors.For(site, at, id)));
            }
        }
        else if (triage is not null)
        {
            var zone = triage.Confirmed;
            var doctorAt = triage.PerformedAt.AddMinutes(Math.Max(1, rng.LogNormal(parameters.Number("doctorWaitMinutes", zone), parameters.Number("spread"))));
            var leaveAt = arrivedAt.AddMinutes(rng.LogNormal(parameters.Number("lengthOfStayMinutes", zone), parameters.Number("spread")));
            leaveAt = leaveAt > doctorAt ? leaveAt : doctorAt.AddMinutes(rng.Between(5, 30));
            var kind = rng.Weighted(parameters.Mix("dispositionMix", zone));
            seen = doctorAt <= asOf ? Trim(doctorAt) : null;
            disposition = seen is { } by && leaveAt <= asOf ? new(kind, Trim(leaveAt), Doctors.For(site, Trim(leaveAt) > by ? Trim(leaveAt) : by, id)) : null;
        }

        return new(id, site, patient, !returning, token, day, arrivedAt, mode, broughtDead, phoneSkip,
            patient.Address is null ? "not_known" : null,
            minor ? Name(rng.Chance(0.5) ? "female" : "male", rng) : null, minor ? rng.Pick(new[] { "mother", "father" }) : null,
            [.. flags], siteMode, triage, seen, disposition);
    }

    internal (SyntheticPatient, bool Pregnant) NewPatient(DateTimeOffset at, bool broughtDead, Rng rng)
    {
        var band = rng.Weighted(parameters.Mix("ageMix"));
        var years = band switch
        {
            "infant" => 0,
            "child1to5" => rng.Between(1, 5),
            "child6to12" => rng.Between(6, 12),
            "teen" => rng.Between(13, 17),
            "adult" => rng.Between(18, 59),
            _ => rng.Between(60, 90),
        };
        var sex = rng.Chance(parameters.Number("femaleShare")) ? "female" : "male";
        var pregnant = sex == "female" && years is >= 18 and <= 45 && rng.Chance(parameters.Number("pregnantShareOfWomen18to45"));
        var unknown = broughtDead || rng.Chance(parameters.Number("unknownPatientShare"));
        var born = DateOnly.FromDateTime(at.DateTime).AddYears(-years).AddDays(-rng.Between(years == 0 ? 45 : 0, years == 0 ? 330 : 364));
        var phone = !unknown && rng.Chance(parameters.Number("phoneShare"))
            ? $"+91 0{rng.Between(0, 9999):0000} {rng.Between(0, 99999):00000}"
            : null;
        // The UHID is the id's random 64 bits: unique across sites like the real index, which a random number is not.
        var id = rng.NewId(at);
        return (new SyntheticPatient(
            id,
            !unknown && rng.Chance(parameters.Number("uhidShare")) ? "SYN" + id.ToString("N")[16..].ToUpperInvariant() : null,
            unknown ? null : Name(sex, rng),
            sex,
            unknown ? null : born,
            unknown ? Math.Max(1, years) : null,
            phone,
            unknown ? null : $"House {rng.Between(1, 400)}, Synthetic Lane, {rng.Pick(Districts)} (syn)",
            unknown,
            unknown ? "Synthetic: scar on left forearm" : null,
            at), pregnant);
    }

    private SyntheticTriage? Triage(int site, Guid arrivalId, DateTimeOffset arrivedAt, DateTimeOffset asOf, int months, string sex, bool pregnant,
        string siteMode, string? planted, Rng rng)
    {
        var zone = rng.Weighted([.. parameters.Mix("zoneSplit")]);
        var failSafe = rng.NextDouble();
        var path = failSafe < parameters.Number("failSafe", "missingInput") ? InputPath.MissingInput
            : failSafe < parameters.Number("failSafe", "missingInput") + parameters.Number("failSafe", "unexpectedInput") ? InputPath.UnexpectedInput
            : planted == "impossible_vital" ? InputPath.ImpossibleVital
            : InputPath.Normal;
        var band = months switch { < 12 => AgeBand.Infant, < 72 => AgeBand.Child1To5, < 156 => AgeBand.Child6To12, < 216 => AgeBand.Teen, _ => AgeBand.Adult };
        var entry = pool.Pick(band, pregnant ? "pregnant" : sex, zone, path, rng);

        // The trial effect: door-to-triage depends on the site's period; Red patients are seen to first.
        var median = DoorToTriageMedian(parameters, seed, site, DateOnly.FromDateTime(arrivedAt.ToOffset(Ist).DateTime), siteMode) * (zone == "red" ? 0.5 : 1);
        var performedAt = Trim(arrivedAt.AddMinutes(Math.Max(1, rng.LogNormal(median, parameters.Number("spread")))));
        if (performedAt > asOf)
        {
            return null;
        }

        var id = rng.NewId(performedAt);
        var inputs = JsonNode.Parse(entry.Inputs)!.AsObject();
        inputs["ageMonths"] = months;
        var flags = new List<string>();
        if (planted == "temperature_missing")
        {
            flags.Add("temperature_missing");
            Manifest.Add(new(planted, arrivalId, id, "temperatureC absent and temperatureNotMeasured not set"));
        }
        else
        {
            inputs["temperatureC"] = Math.Round(36.4 + rng.NextDouble() * (zone == "green" ? 1.6 : 2.6), 1);
        }

        if (path == InputPath.ImpossibleVital)
        {
            Manifest.Add(new(planted!, arrivalId, id, $"spo2 {inputs["spo2"]} is above 100"));
        }

        var suggested = entry.Result.Suggestion;
        var (confirmed, reason) = suggested == "incomplete" ? ("yellow", "Inputs incomplete: kept in Yellow until re-checked") : (suggested, (string?)null);
        if (planted is null && confirmed != "red" && rng.Chance(parameters.Number("overrideWithReason")))
        {
            (confirmed, reason) = (confirmed == "green" ? "yellow" : "red", "Clinical concern: up-triaged by the nurse");
        }

        // Raising needs no reason (ADR 0023), so the error is a Yellow lowered to Green with none. The API keeps such a triage
        // as "other" with no note, flagged. Never Red, and never on a fail-safe path.
        var unexplained = planted == "override_reason_missing" && path == InputPath.Normal && suggested == "yellow";
        if (unexplained)
        {
            (confirmed, reason) = ("green", null);
            flags.Add("override_reason_missing");
            Manifest.Add(new(planted!, arrivalId, id, "yellow lowered to green with no reason"));
        }

        // Lowering draws from its own stream (deterministic per triage). A lowered arrival is Green from here on (doctor wait,
        // stay, re-triage interval), and its Green stay can take one more draw from the hour's stream, so later arrivals in
        // that site-hour may shift. Only at a site on TriageHub: control periods are paper triage, keyed in later.
        var lowering = Rng.For(seed, $"lowering:{id}");
        (string Code, string? Note)? lowered = null;
        if (planted is null && path == InputPath.Normal && siteMode == "triagehub" && suggested == "yellow" && confirmed == "yellow"
            && lowering.Chance(parameters.Number("lowering", "share")))
        {
            var code = lowering.Weighted(parameters.Mix("lowering", "reasons"));
            lowered = (code, code switch
            {
                "clinical_judgement" => lowering.Pick(JudgementNotes),
                "other" => lowering.Pick(OtherNotes),
                _ => null,
            });
            (confirmed, reason) = ("green", null);
        }

        var receivedAt = performedAt.AddSeconds(rng.Between(2, 20));
        var late = planted == "late_entry" && performedAt.AddHours(6) <= asOf;
        if (late)
        {
            receivedAt = performedAt.AddMinutes(rng.Between(120, 360));
            Manifest.Add(new(planted!, arrivalId, id, $"received {(receivedAt - performedAt).TotalMinutes:0} min after it was performed"));
        }

        return new(id, performedAt, receivedAt, Ids.Nurse(site), inputs.ToJsonString(), [.. flags], suggested, entry.Result.FiredRules,
            confirmed, reason, entry.Result.Json, late, path)
        { OverrideReasonCode = unexplained ? "other" : lowered?.Code, OverrideNote = lowered?.Note };
    }

    /// <summary>
    /// The median door-to-triage for a site on a day: the mode's median (the invented trial effect) times the site's factor
    /// and a seeded drift for the period, shared by the arrivals and the daily rollups so both tell the same story.
    /// </summary>
    public static double DoorToTriageMedian(Parameters parameters, ulong seed, int site, DateOnly day, string mode)
    {
        var start = DateOnly.Parse(parameters.Text("trial", "trialStart"), CultureInfo.InvariantCulture);
        var period = day < start ? -1 : (day.DayNumber - start.DayNumber) / (int)parameters.Number("trial", "periodDays");
        var factors = parameters.Numbers("trial", "siteFactor");
        var drift = parameters.Number("trial", "periodVariation") * (2 * Rng.For(seed, FormattableString.Invariant($"period:S{site:00}:{period}")).NextDouble() - 1);
        return parameters.Number("trial", "doorToTriageMinutes", mode) * factors[(site - 1) % factors.Length] * (1 + drift);
    }

    /// <summary>Stepped wedge: site n switches from control to TriageHub on trialStart + n × periodDays.</summary>
    public DateTimeOffset SwitchDate(int site) =>
        new DateTimeOffset(DateOnly.Parse(parameters.Text("trial", "trialStart"), CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue), Ist)
            .AddDays(site * parameters.Number("trial", "periodDays"));

    internal static string Name(string sex, Rng rng) =>
        $"{(char)('A' + rng.Between(0, 19))}. {rng.Pick(sex == "female" ? FemaleNames : MaleNames)} (syn)";

    private static DateTimeOffset Trim(DateTimeOffset t) => new(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, t.Offset);
}
