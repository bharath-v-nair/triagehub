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

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };

    public static void Generate(Parameters parameters, string profileName, ulong seed, DateTimeOffset now, string directory, int poolSize = 4)
    {
        Directory.CreateDirectory(directory);
        var profile = parameters.Profile(profileName);
        var generator = new Generator(parameters, new VitalsPool(seed, poolSize), seed);
        var summary = new Summary();
        var snapshot = new List<object>();
        using (var sql = new StreamWriter(Path.Combine(directory, "data.sql"), false, new UTF8Encoding(false)) { NewLine = "\n" })
        {
            sql.Write($"-- Synthetic data (ADR 0008): profile {profileName}, seed {seed}. Run as triagehub_system; safe to re-run.\n");
            if (HistorySql(parameters, profile, seed, now) is { } history)
            {
                sql.Write(history);
            }

            foreach (var batch in generator.Arrivals(profile, now).Chunk(ArrivalsPerTransaction))
            {
                sql.Write(Batch(batch, profile.Hours is not null, now));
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
        Write(directory, "manifest.json", new { profile = profileName, seed, plantedErrors = generator.Manifest, plantedOps = PlantedOps(profileName) });
        Write(directory, "summary.json", summary.ToJson(profileName, seed, from, to, parameters));
        if (profileName == "snapshot")
        {
            Write(directory, "snapshot.json", new { version = $"synthetic-{seed}-{to:yyyyMMddTHHmm}", synthetic = true, arrivals = snapshot });
        }
    }

    /// <summary>Generates a profile straight into a database as the system role, one transaction per batch.</summary>
    public static async Task<int> LoadAsync(Parameters parameters, string profileName, ulong seed, DateTimeOffset now, string connectionString, int poolSize = 4)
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

        foreach (var batch in generator.Arrivals(profile, now).Chunk(ArrivalsPerTransaction))
        {
            await using var command = new NpgsqlCommand(Batch(batch, profile.Hours is not null, now), connection);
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

        return count;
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
        return History.Sql(History.Schedule(parameters), History.Days(parameters, seed, today, profile.Scale));
    }

    private static string Batch(SyntheticArrival[] batch, bool events, DateTimeOffset asOf)
    {
        var sql = new StringBuilder(SqlWriter.Begin);
        foreach (var a in batch)
        {
            SqlWriter.Load(sql, a, events, asOf);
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
