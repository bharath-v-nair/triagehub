using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Research.Internal;

/// <summary>What goes into the files of a freeze, read once. The visits file is written while it is read.</summary>
internal sealed record FrozenSet(FreezeFile Visits, int People, int Hidden, SortedDictionary<string, int> PerSite, List<string?[]> Queries, int OpenQueries,
    List<(string Check, long Count)> StillFound);

/// <summary>Reads the frozen set from one state of the reporting copy and makes its files (LLD phase 2 §6).</summary>
internal static class FreezeBuild
{
    public const int SmallGroup = 5;

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly int AgeBand = Dictionary.Visits.ToList().FindIndex(v => v.Name == "age_band");

    // Site codes come in as one JSON object: the reading role has no right to the table of sites.
    private static readonly string VisitsSql = $"""
        select f.person_id, s.code, {string.Join(", ", Dictionary.Visits.Select(v => v.Sql))}
          from analytics.research_visit f cross join lateral (select $2::jsonb ->> f.site_id::text as code) s
         where f.day <= $1
         order by f.arrived_at nulls last, f.research_id
        """;

    private static readonly string[] QueryHeader =
        ["query_id", "research_id", "site", "check", "field", "old_value", "status", "answer", "new_value", "applied", "raised_at", "answered_at", "closed_at"];

    public static async Task<FrozenSet> ReadAsync(RequestTransaction system, DatabaseConnections connections, DateOnly cutoff, CancellationToken cancel)
    {
        string codes;
        await using (var command = system.CreateCommand("select jsonb_object_agg(id, code)::text from trial.site"))
        {
            codes = (string)(await command.ExecuteScalarAsync(cancel))!;
        }

        var people = new HashSet<Guid>();
        var hidden = 0;
        var perSite = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var (visits, found) = await connections.ReadCopyAsync(async copy =>
        {
            await copy.AllowLongReadsAsync(cancel);
            var unnamed = SmallGroups.People(await copy.RowsAsync(
                "select distinct person_id, sex, age_band from analytics.research_visit where day <= $1 and age_band is not null",
                r => (r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2)), cancel, cutoff), SmallGroup);

            using var file = new FreezeFileWriter();
            file.Row(Dictionary.Visits.Select(v => v.Name));
            await copy.EachAsync(VisitsSql, r =>
            {
                var cells = Cells(r, 2);
                people.Add(r.GetGuid(0));
                perSite[r.GetString(1)] = perSite.GetValueOrDefault(r.GetString(1)) + 1;
                if (cells[AgeBand] is not null && unnamed.Contains(r.GetGuid(0)))
                {
                    cells[AgeBand] = null;
                    hidden++;
                }

                file.Row(cells);
            }, cancel, cutoff, new NpgsqlParameter { Value = codes, NpgsqlDbType = NpgsqlDbType.Text });

            return (file.Done("visits.csv", perSite.Values.Sum()), await copy.RowsAsync($"""
                select c.code, count(*) from analytics.research_visit v
                  cross join lateral (values {string.Join(", ", Checks.All.Select(c => $"('{c.Code}', {c.Found})"))}) c (code, hit)
                 where c.hit and v.day <= $1 group by 1 order by 1
                """, r => (r.GetString(0), r.GetInt64(1)), cancel, cutoff));
        }, cancel);

        // "applied" reads the copy itself: a closed answer about a triage that an earlier one replaced later is not in it. A corrected
        // time that is still before the arrival is in the copy, but does not settle the check. Two paper entries are settled on the form itself.
        const string At = "'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"'";
        await using var read = system.CreateCommand($"""
            select q.id::text, q.research_id::text, s.code, q.check_code, q.field, q.old_value, q.status, q.answer, q.new_value,
                   case when q.status = 'closed' and (q.check_code = any (v.resolved_checks)
                          or q.check_code = 'triage_before_arrival' and q.answer = 'corrected' and v.triaged_at = q.new_value::timestamptz
                          or q.check_code = '{Checks.EntriesDiffer}' and not v.entries_differ) then '1' else '0' end,
                   to_char(q.raised_at at time zone 'utc', {At}), to_char(q.answered_at at time zone 'utc', {At}), to_char(q.closed_at at time zone 'utc', {At})
              from research.data_query q
              join trial.site s on s.id = q.site_id
              join analytics.research_visit v on v.research_id = q.research_id
             where v.day <= $1
             order by q.raised_at, q.id
            """, cutoff);
        await using var reader = await read.ExecuteReaderAsync(cancel);
        var queries = new List<string?[]>();
        while (await reader.ReadAsync(cancel))
        {
            queries.Add(Cells(reader, 0));
        }

        return new(visits, people.Count, hidden, perSite, queries, queries.Count(q => q[6] != "closed"), found);
    }

    private static string?[] Cells(NpgsqlDataReader reader, int from)
    {
        var cells = new string?[reader.FieldCount - from];
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i] = reader.IsDBNull(i + from) ? null : reader.GetString(i + from);
        }

        return cells;
    }

    public static List<FreezeFile> Files(int number, string label, DateOnly cutoff, DateTimeOffset refreshed, DateTimeOffset created, int? replaces, FrozenSet set)
    {
        List<FreezeFile> files =
        [
            set.Visits,
            FreezeFile.Table("data-queries.csv", QueryHeader, set.Queries),
            FreezeFile.Table("data-dictionary.csv", ["variable", "type", "values", "meaning"], Dictionary.Visits.Select(v => new[] { v.Name, v.Type, v.Values, v.Meaning })),
            FreezeFile.Of("README.txt", Readme(number, label, cutoff, refreshed, created, replaces, set)),
        ];
        files.Add(FreezeFile.Of("manifest.json", new JsonObject
        {
            ["freeze"] = number,
            ["label"] = label,
            ["lastDay"] = cutoff.ToString("O"),
            ["dataRefreshedAt"] = refreshed.ToString("O"),
            ["createdAt"] = created.ToString("O"),
            ["replaces"] = replaces,
            ["files"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["rows"] = f.Rows, ["bytes"] = f.Bytes, ["sha256"] = f.Sha256 })]),
        }.ToJsonString(Readable) + "\n"));
        return files;
    }

    private static string Readme(int number, string label, DateOnly cutoff, DateTimeOffset refreshed, DateTimeOffset created, int? replaces, FrozenSet set)
    {
        static string Ist(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(5.5)).ToString("yyyy-MM-dd HH:mm 'IST'", CultureInfo.InvariantCulture);
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');
        Line($"TriageHub data freeze {number}: {label}");
        Line($"Generated demo data. No real patient is in these files.");
        Line($"");
        Line($"Made: {Ist(created)}, from the study data of {Ist(refreshed)}.");
        if (replaces is { } old)
        {
            Line($"Replaces freeze {old}. Use this one.");
        }

        Line($"Included: every visit up to {cutoff:yyyy-MM-dd} at {set.PerSite.Count} sites. Training visits are left out.");
        Line($"Visits: {set.Visits.Rows} of {set.People} people ({string.Join(", ", set.PerSite.Select(s => $"{s.Key} {s.Value}"))}).");
        Line($"Visits of one patient on paper forms cannot be linked: each form counts as a person of its own.");
        Line($"A visit that was still going on at the refresh, or that a tablet without network had not sent yet, is incomplete or not here.");
        Line($"Answers to data queries closed after the refresh are included.");
        Line($"Data queries not closed yet: {set.OpenQueries}. Their values are the ones from the site's record.");
        Line($"");
        Line($"Files");
        Line($"  visits.csv           one row for each visit, first triage only");
        Line($"  data-queries.csv     each question to a site and its answer. applied = 1: visits.csv takes the answer into account");
        Line($"  data-dictionary.csv  what each column of visits.csv means, its unit and its codes");
        Line($"  manifest.json        rows, size and SHA-256 of each file");
        Line($"Text is UTF-8. An empty cell is a missing value.");
        Line($"");
        Line($"Privacy");
        Line($"  No name, phone, address, hospital number, birth date or staff name. Ids are random.");
        Line($"  Exact times are kept, because the study measures minutes. So the files are still personal data: do not share them.");
        Line($"  Age is in 5-year bands. {set.Hidden} visits have their age band left out: fewer than {SmallGroup} people share that sex and age band, or the");
        Line($"  person has another visit like that. If a site corrects an age, two freezes together can tell a band that one leaves out.");
        Line($"");
        Line($"Records the checks still find in visits.csv");
        foreach (var (check, count) in set.StillFound)
        {
            Line($"  {check}: {count}");
        }

        Line($"");
        Line($"To check a file: shasum -a 256 visits.csv, then compare with manifest.json.");
        return text.ToString();
    }
}
