using System.Globalization;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace TriageHub.Synthetic;

/// <summary>
/// The generator's outputs (ADR 0008): <c>data.sql</c> (full, trimmed or demo), <c>manifest.json</c> (planted errors),
/// <c>summary.json</c> (counts, the trial effect and every parameter label) and, for the snapshot profile,
/// <c>snapshot.json</c> for the read-only tour before sign-in (review S22). Every file is byte-identical for the same seed.
/// </summary>
public static class Outputs
{
    public const ulong DefaultSeed = 20261029;

    private const int ArrivalsPerTransaction = 200;

    /// <summary>
    /// A study arrival brings all its re-triages, about six triages in place of one, and the hosted demo loads the study with a heap of
    /// 64 MB: the text of 200 arrivals does not fit there.
    /// </summary>
    private const int StudyArrivalsPerTransaction = 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };

    public static void Generate(Parameters parameters, string profileName, ulong seed, DateTimeOffset now, string directory, int poolSize = 4)
    {
        Directory.CreateDirectory(directory);
        var profile = parameters.Profile(profileName);
        var generator = new Generator(parameters, new VitalsPool(seed, poolSize), seed);
        var summary = new Summary();
        var snapshot = new List<object>();
        var ids = new HashSet<Guid>();
        using (var sql = new StreamWriter(Path.Combine(directory, "data.sql"), false, new UTF8Encoding(false)) { NewLine = "\n" })
        {
            sql.Write($"-- Synthetic data (ADR 0008): profile {profileName}, seed {seed}. Run as triagehub_system; safe to re-run.\n");
            if (HistorySql(parameters, profile, seed, now) is { } history)
            {
                sql.Write(history);
            }

            foreach (var batch in Arrivals(generator, profile, now).Chunk(ArrivalsPerTransaction))
            {
                ids.UnionWith(batch.Select(a => a.Id));
                sql.Write(Batch(batch, profile.Hours is not null, now, profileName == "study" ? parameters : null));
                foreach (var a in batch)
                {
                    summary.Add(a);
                    if (profileName == "snapshot")
                    {
                        snapshot.Add(SnapshotRow(a));
                    }
                }
            }

            if (profileName == "demo")
            {
                sql.Write(SqlWriter.DeviceState(now));
            }
        }

        var (from, to) = Generator.Window(profile, now);
        Write(directory, "manifest.json", new { profile = profileName, seed, plantedErrors = generator.Manifest.Where(e => ids.Contains(e.ArrivalId)), plantedOps = PlantedOps(profileName) });
        Write(directory, "summary.json", summary.ToJson(profileName, seed, from, to, parameters));
        if (profileName == "snapshot")
        {
            Write(directory, "snapshot.json", new { version = $"synthetic-{seed}-{to:yyyyMMddTHHmm}", synthetic = true, arrivals = snapshot });
        }
    }

    /// <summary>Generates a profile straight into a database as the system role, one transaction per batch.</summary>
    /// <param name="loaded">Filled with the arrivals written, for tests that compare with them.</param>
    /// <param name="planted">Filled with the planted errors among <paramref name="loaded"/>.</param>
    public static async Task<int> LoadAsync(Parameters parameters, string profileName, ulong seed, DateTimeOffset now, string connectionString, int poolSize = 4,
        List<SyntheticArrival>? loaded = null, List<PlantedError>? planted = null)
    {
        var generator = new Generator(parameters, new VitalsPool(seed, poolSize), seed);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var count = 0;
        var profile = parameters.Profile(profileName);
        // The doctors the arrivals name (dispositions, "With"), before the arrivals.
        await using (var staff = new NpgsqlCommand(Doctors.StaffSql(), connection))
        {
            await staff.ExecuteNonQueryAsync();
        }

        if (HistorySql(parameters, profile, seed, now) is { } history)
        {
            await using var schedule = new NpgsqlCommand(history, connection);
            await schedule.ExecuteNonQueryAsync();
        }

        foreach (var batch in Arrivals(generator, profile, now).Chunk(profileName == "study" ? StudyArrivalsPerTransaction : ArrivalsPerTransaction))
        {
            loaded?.AddRange(batch);
            await using var command = new NpgsqlCommand(Batch(batch, profile.Hours is not null, now, profileName == "study" ? parameters : null), connection);
            await command.ExecuteNonQueryAsync();
            count += batch.Length;
        }

        if (profileName == "demo")
        {
            await using var devices = new NpgsqlCommand(SqlWriter.DeviceState(now), connection);
            await devices.ExecuteNonQueryAsync();
            await using var doctors = new NpgsqlCommand(Doctors.SessionsSql(now), connection);
            await doctors.ExecuteNonQueryAsync();
        }

        if (planted is not null)
        {
            var ids = loaded?.Select(a => a.Id).ToHashSet();
            planted.AddRange(generator.Manifest.Where(e => ids?.Contains(e.ArrivalId) ?? true));
        }

        return count;
    }

    /// <summary>
    /// The profile's arrivals. The study profile keeps only finished stays, so no old arrival stays open on today's board.
    /// </summary>
    internal static IEnumerable<SyntheticArrival> Arrivals(Generator generator, Profile profile, DateTimeOffset now)
    {
        if (profile.StartDate is null)
        {
            return generator.Arrivals(profile, now);
        }

        // A patient is written with their first arrival: when that one is left out, so are their later ones.
        var written = new HashSet<Guid>();
        return generator.Arrivals(profile, now, now)
            .Where(a => a.Disposition is not null && a.Disposition.At <= now && (a.NewPatient ? written.Add(a.Patient.Id) : written.Contains(a.Patient.Id)));
    }

    /// <summary>Ops scenarios planted in the demo profile, so the ops view (S7) can be checked against them.</summary>
    private static object[] PlantedOps(string profileName) => profileName == "demo"
        ? [new { kind = "device_backlog", deviceId = SqlWriter.StuckDevice, detail = "site 3 tablet: 2 unsent for 16 min, last seen 14 min ago (N33 alert)" }]
        : [];

    /// <summary>The schedule and the rollups of every closed trial day before the window's last day (S8); null unless the profile asks.</summary>
    private static string? HistorySql(Parameters parameters, Profile profile, ulong seed, DateTimeOffset now)
    {
        if (!profile.History)
        {
            return null;
        }

        var today = DateOnly.FromDateTime(Generator.Window(profile, now).To.ToOffset(Generator.Ist).DateTime);
        return History.Sql(History.Schedule(parameters), History.Days(parameters, seed, today, profile.StartDate is null ? profile.Scale : 1.0));
    }

    /// <param name="study">The study's parameters: its arrivals also get their re-triages, on time as often as their period's planted share.</param>
    private static string Batch(SyntheticArrival[] batch, bool events, DateTimeOffset asOf, Parameters? study)
    {
        var sql = new StringBuilder(SqlWriter.Begin);
        foreach (var a in batch)
        {
            SqlWriter.Load(sql, a, events, asOf, 1 - study?.Number("trial", "retriageOnTimeShare", a.SiteMode));
        }

        return sql.Append(SqlWriter.Commit).ToString();
    }

    private static object SnapshotRow(SyntheticArrival a) => new
    {
        arrivalId = a.Id,
        siteCode = a.SiteCode,
        token = a.TokenNo.ToString(CultureInfo.InvariantCulture),
        arrivedAt = a.ArrivedAt,
        name = a.Patient.Name ?? "Unknown patient (syn)",
        sex = a.Patient.Sex,
        mode = a.Mode,
        zone = a.Zone,
        stage = a.Stage,
        status = a.Status,
        triagedAt = a.Triage?.PerformedAt,
        nextRetriageDueAt = a.NextRetriageDueAt,
        firstDoctorAt = a.FirstDoctorAt,
        disposition = a.Disposition?.Kind,
        isSynthetic = true,
    };

    private static void Write(string directory, string name, object value) =>
        File.WriteAllText(Path.Combine(directory, name), JsonSerializer.Serialize(value, Json) + "\n", new UTF8Encoding(false));

    private sealed class Summary
    {
        private readonly SortedDictionary<string, int> _counts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<double>> _doorToTriage = new() { ["control"] = [], ["triagehub"] = [] };

        public void Add(SyntheticArrival a)
        {
            Count("arrivals");
            Count($"stateZone.{a.Zone ?? "none"}");
            Count($"status.{a.Status}");
            if (a.Triage is { } t)
            {
                Count($"suggested.{t.Suggested}");
                Count($"confirmed.{t.Confirmed}");
                Count($"inputPath.{t.Path}");
                _doorToTriage[a.SiteMode].Add((t.PerformedAt - a.ArrivedAt).TotalMinutes);
            }
        }

        public object ToJson(string profile, ulong seed, DateTimeOffset from, DateTimeOffset to, Parameters parameters) => new
        {
            profile,
            seed,
            from,
            to,
            counts = _counts,
            // The synthetic trial effect, labelled as invented: median door-to-triage per stepped-wedge period.
            doorToTriageMedianMinutes = _doorToTriage.Where(d => d.Value.Count > 0).ToDictionary(d => d.Key, d => Math.Round(Median(d.Value), 1)),
            labels = parameters.Labels().Select(l => new { path = l.Path, label = l.Label }),
        };

        private void Count(string key) => _counts[key] = _counts.GetValueOrDefault(key) + 1;

        private static double Median(List<double> values)
        {
            values.Sort();
            return values[values.Count / 2];
        }
    }
}
