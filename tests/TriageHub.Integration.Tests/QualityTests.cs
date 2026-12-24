using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The data quality checks (ADR 0033) scored on the study data: every error the generator planted, over the real API, with
/// the false alarms counted. The generator's own list is the answer key; the checks never read the flags it sets.
/// </summary>
public sealed class QualityTests(QualityTests.Environment env, ITestOutputHelper output) : IClassFixture<QualityTests.Environment>
{
    private const string Quality = "/api/v1/research/quality";

    /// <summary>The planted kinds and the check that must find each.</summary>
    private static readonly Dictionary<string, string> CheckOf = new()
    {
        ["temperature_missing"] = "temperature_missing",
        ["impossible_vital"] = "spo2_impossible",
        ["late_entry"] = "late_entry",
        ["phone_skip_reason_missing"] = "phone_reason_missing",
        ["override_reason_missing"] = "override_reason_missing",
        ["duplicate_registration"] = "duplicate_registration",
    };

    /// <summary>Vitals the generator leaves out on its fail-safe path: real gaps, not on its error list.</summary>
    private static readonly Dictionary<string, string> VitalOf = new()
    {
        ["respiratory_rate_missing"] = "respiratoryRate",
        ["spo2_missing"] = "spo2",
        ["heart_rate_missing"] = "heartRate",
        ["systolic_bp_missing"] = "systolicBp",
    };

    /// <summary>One database for the class, with the study profile loaded and the copy refreshed once.</summary>
    public sealed class Environment(PostgresFixture postgres) : IAsyncLifetime
    {
        internal SessionEnvironment Session { get; } = new(postgres);

        internal List<SyntheticArrival> Loaded { get; } = [];

        internal List<PlantedError> Planted { get; } = [];

        internal Browser Analyst { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            await Session.InitializeAsync();
            await Outputs.LoadAsync(Parameters.Load(), "study", Outputs.DefaultSeed, Session.Clock.GetUtcNow(), Session.Database.System, poolSize: 2, Loaded, Planted);
            Analyst = await Session.CentralAsync("Analyst");
            Assert.True((await Analyst.PostAsync("/api/v1/research/copy/refresh")).IsSuccessStatusCode);
        }

        public ValueTask DisposeAsync() => Session.DisposeAsync();
    }

    [Fact]
    public async Task The_checks_find_every_planted_error_and_only_a_quick_return_is_a_false_alarm()
    {
        var source = (await env.Session.ScalarAsync("select string_agg(research_id || '=' || source_id, ',') from research.pseudonym where kind = 'visit'"))
            .Split(',').Select(p => p.Split('=')).ToDictionary(p => Guid.Parse(p[0]), p => Guid.Parse(p[1]));
        var checks = (await CountsAsync()).GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("code").GetString()!).ToList();
        Assert.Equal(18, checks.Count);
        var (planted, found, falseAlarms) = (0, 0, 0);
        foreach (var check in checks)
        {
            var findings = (await FindingsAsync(check)).Select(id => source[id]).ToHashSet();
            var kind = CheckOf.FirstOrDefault(c => c.Value == check).Key;
            var expected = kind is not null ? env.Planted.Where(p => p.Kind == kind).Select(p => p.ArrivalId).ToHashSet()
                : VitalOf.TryGetValue(check, out var vital)
                    ? env.Loaded.Where(a => a.Triage is { } t && JsonNode.Parse(t.Inputs)![vital] is null).Select(a => a.Id).ToHashSet()
                    : [];
            output.WriteLine($"{check}: expected {expected.Count}, found {findings.Intersect(expected).Count()}, false alarms {findings.Except(expected).Count()}");
            // The one kind of false alarm: a patient who truly came back within 30 minutes. The data cannot tell that from a
            // double registration; the site can, by answering the data query.
            var cameBack = check == "duplicate_registration" ? CameBackSoon().Except(expected) : [];
            Assert.Equal(expected.Union(cameBack).Order(), findings.Order());
            if (kind is not null)
            {
                Assert.True(expected.Count >= 5, $"{kind}: too few planted to prove anything");
                planted += expected.Count;
                found += findings.Intersect(expected).Count();
            }

            falseAlarms += findings.Except(expected).Count();
        }

        output.WriteLine($"Planted {planted}, found {found}, false alarms {falseAlarms}, in {env.Loaded.Count} arrivals");
        Assert.Equal((env.Planted.Count, env.Planted.Count), (planted, found));
        Assert.True(falseAlarms * 20 <= found, $"{falseAlarms} false alarms for {found} errors found: over 5%");
    }

    /// <summary>Arrivals of a person who was registered at the same site in the 30 minutes before, from the generated data itself.</summary>
    private IEnumerable<Guid> CameBackSoon() => env.Loaded.GroupBy(a => (a.SiteId, a.Patient.Id)).SelectMany(person =>
    {
        var visits = person.OrderBy(a => a.ArrivedAt).ToList();
        return visits.Skip(1).Where((a, i) => a.ArrivedAt - visits[i].ArrivedAt <= TimeSpan.FromMinutes(30)).Select(a => a.Id);
    });

    [Fact]
    public async Task The_study_data_covers_every_site_and_trial_period_and_leaves_no_patient_on_the_board()
    {
        var today = env.Session.Clock.GetUtcNow().ToOffset(TimeSpan.FromHours(5.5)).ToString("yyyy-MM-dd");
        Assert.Equal("7", await env.Session.ScalarAsync("select count(distinct site_id) from analytics.research_visit"));
        Assert.Equal("0", await env.Session.ScalarAsync("select count(*) from analytics.research_visit where period_index is null or site_mode is null"));
        // Every period of every site that has begun holds rows.
        Assert.Equal(
            await env.Session.ScalarAsync($"select count(*) from trial.site_mode_period where planned_starts_on < date '{today}'"),
            await env.Session.ScalarAsync("select count(*) from (select distinct site_id, period_index from analytics.research_visit) p"));
        Assert.Equal("0", await env.Session.ScalarAsync("select count(*) from triage.arrival_state where status <> 'closed'"));
        Assert.Equal(env.Loaded.Count.ToString(), await env.Session.ScalarAsync("select count(*) from registration.arrival"));
    }

    [Fact]
    public async Task The_counts_by_site_and_week_add_up_to_the_records_and_a_filter_narrows_them()
    {
        var body = await CountsAsync();
        Assert.Equal(["S01", "S02", "S03", "S04", "S05", "S06", "S07"], body.GetProperty("sites").EnumerateArray().Select(s => s.GetProperty("code").GetString()!));
        Assert.Equal(env.Loaded.Count, body.GetProperty("totals").EnumerateArray().Sum(t => t.GetProperty("visits").GetInt32()));
        var late = body.GetProperty("counts").EnumerateArray().Where(c => c.GetProperty("check").GetString() == "late_entry").ToList();
        Assert.Equal((await FindingsAsync("late_entry")).Count, late.Sum(c => c.GetProperty("count").GetInt32()));

        var one = late[0];
        var filtered = await FindingsAsync("late_entry", $"&siteId={one.GetProperty("siteId").GetString()}&week={one.GetProperty("weekStart").GetString()}");
        Assert.Equal(one.GetProperty("count").GetInt32(), filtered.Count);
        Assert.NotEqual("0", await env.Session.ScalarAsync("select count(*) from audit.audit_log where entity = 'research.finding' and actor_id is not null"));
    }

    [Theory]
    [InlineData("?check=drop")]
    [InlineData("")]
    [InlineData("?check=late_entry&page=0")]
    public async Task An_unknown_check_or_page_is_refused(string query) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await env.Analyst.GetAsync(Quality + "/findings" + query)).StatusCode);

    [Fact]
    public async Task Only_a_researcher_reads_the_findings()
    {
        var coordinator = await env.Session.CentralAsync("Coordinator");
        Assert.Equal(HttpStatusCode.Forbidden, (await coordinator.GetAsync(Quality)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await coordinator.GetAsync(Quality + "/findings?check=late_entry")).StatusCode);
    }

    [Fact]
    public async Task Without_the_read_only_connection_research_data_answers_not_available()
    {
        await using var api = env.Session.Create(new() { ["ConnectionStrings:Analyst"] = "" });
        var staff = await env.Session.NewStaffAsync("Analyst", null, SessionEnvironment.TotpSecret);
        var (browser, _) = await env.Session.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop", api);
        Assert.True((await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(env.Session.Clock.GetUtcNow()))).IsSuccessStatusCode);
        foreach (var path in new[] { "/api/v1/research/copy", Quality, Quality + "/findings?check=late_entry" })
        {
            var response = await browser.GetAsync(path);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("not_available", (await Browser.JsonAsync(response)).GetProperty("code").GetString());
        }
    }

    private async Task<JsonElement> CountsAsync()
    {
        var response = await env.Analyst.GetAsync(Quality);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    /// <summary>Every record a check finds, page by page.</summary>
    private async Task<List<Guid>> FindingsAsync(string check, string filter = "")
    {
        var ids = new List<Guid>();
        for (var page = 1; ; page++)
        {
            var body = await Browser.JsonAsync(await env.Analyst.GetAsync($"{Quality}/findings?check={check}&page={page}{filter}"));
            ids.AddRange(body.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("researchId").GetGuid()));
            if (ids.Count >= body.GetProperty("total").GetInt32())
            {
                Assert.Equal(ids.Count, ids.Distinct().Count());
                return ids;
            }
        }
    }
}
