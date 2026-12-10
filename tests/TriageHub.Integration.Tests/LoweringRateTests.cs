using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace TriageHub.Integration.Tests;

/// <summary>
/// ADR 0023 §6: the seven-site overview shows, per site and period, the lowering rate (lowered triages ÷ all triages) and its
/// split by reason. Read live from the triages, by IST day of the clinical time; training arrivals left out; no staff field.
/// This class owns its database, so the counts are exact.
/// </summary>
public sealed class LoweringRateTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 0, 0, Ist);

    internal static object Triage(DateTimeOffset at, string suggested, string confirmed, string? code = null, string? note = null,
        string? legacyReason = null, JsonObject? inputs = null, string? stubToken = null) => new
        {
            performedAt = at.ToUniversalTime(),
            ruleVersionId = TriageTests.RuleV1,
            inputs = inputs ?? TriageTests.Inputs(),
            suggestedZone = suggested,
            firedRules = Array.Empty<string>(),
            confirmedZone = confirmed,
            overrideReasonCode = code,
            overrideNote = note,
            overrideReason = legacyReason,
            stubToken,
        };

    [Fact]
    public async Task Each_period_shows_its_triages_the_lowered_ones_and_why()
    {
        await PeriodsAsync();
        var red = TriageTests.Inputs(i => i["heartRate"] = 130);

        // Either side of midnight IST on the day Period 2 starts: the IST day decides the period.
        var night = await SiteAsync(SessionEnvironment.Site1, new DateTimeOffset(2026, 11, 30, 23, 52, 0, Ist));
        await night.TriageAsync(new DateTimeOffset(2026, 11, 30, 23, 55, 0, Ist), "yellow", "green", "clinical_judgement", "Settled");
        await night.TriageAsync(new DateTimeOffset(2026, 12, 1, 0, 5, 0, Ist), "yellow", "green", "remeasured_normal");

        var site1 = await SiteAsync(SessionEnvironment.Site1, Now.AddMinutes(-5));
        var site2 = await SiteAsync(SessionEnvironment.Site2, Now.AddMinutes(-5));

        await site1.TriageAsync(Now, "red", "yellow", "wrong_reading", inputs: red);           // a nurse's lowering of Red still counts
        await site1.TriageAsync(Now, "incomplete", "green");                                   // lowered with no reason: other
        await site1.TriageAsync(Now, "yellow", "green", legacyReason: "Known baseline");       // an older app's text
        await site1.TriageAsync(Now, "green", "red");                                          // raised: not lowered
        await site1.TriageAsync(Now, "incomplete", "yellow");                                  // raised: not lowered
        await site1.TriageAsync(Now, "yellow", "yellow");                                      // kept
        await site1.TriageAsync(Now, "yellow", "green", "doctor_advised", training: true);     // training: left out
        await site2.TriageAsync(Now, "yellow", "green", "normal_for_patient", role: "Doctor");
        await site1.StubTriageMergedLateAsync(Now, "yellow", "green", "doctor_advised");     // offline: stub row + merged copy, counted once

        env.Clock.Now = Now.ToUniversalTime();
        var overview = await (await CentralAsync()).GetAsync("/api/v1/overview/sites");
        Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
        var body = await Browser.JsonAsync(overview);
        var sites = body.GetProperty("sites").EnumerateArray().ToDictionary(s => s.GetProperty("siteId").GetGuid());

        var one = Cells(sites[SessionEnvironment.Site1]);
        Assert.Equal((1, 1, "clinical_judgement=1"), Lowering(one[0]));
        Assert.Equal((8, 5, "doctor_advised=1 normal_for_patient=1 other=1 remeasured_normal=1 wrong_reading=1"), Lowering(one[1]));
        Assert.Equal(JsonValueKind.Null, one[2].GetProperty("lowering").ValueKind);

        var two = Cells(sites[SessionEnvironment.Site2]);
        Assert.Equal((0, 0, ""), Lowering(two[0]));
        Assert.Equal((1, 1, "normal_for_patient=1"), Lowering(two[1]));

        Assert.Empty(FieldNames(body).Intersect(["triagedBy", "staffId", "arrivalId", "triageId", "overrideNote"]));
    }

    private static List<JsonElement> Cells(JsonElement site) =>
        [.. site.GetProperty("periods").EnumerateArray().OrderBy(p => p.GetProperty("index").GetInt32())];

    /// <summary>Triages, lowered, and the reasons that occur as "code=n", sorted; all six codes are always present.</summary>
    private static (int, int, string) Lowering(JsonElement cell)
    {
        var lowering = cell.GetProperty("lowering");
        var reasons = lowering.GetProperty("reasons").EnumerateObject().ToList();
        Assert.Equal(["clinical_judgement", "doctor_advised", "normal_for_patient", "other", "remeasured_normal", "wrong_reading"],
            reasons.Select(r => r.Name).Order());
        return (lowering.GetProperty("triages").GetInt32(), lowering.GetProperty("lowered").GetInt32(),
            string.Join(' ', reasons.Where(r => r.Value.GetInt32() > 0).Select(r => $"{r.Name}={r.Value.GetInt32()}").Order()));
    }

    /// <summary>Two sites: Period 1 control in November, Period 2 TriageHub in December (now), Period 3 planned.</summary>
    private async Task PeriodsAsync()
    {
        var rows = new[] { SessionEnvironment.Site1, SessionEnvironment.Site2 }.SelectMany(site => new[]
        {
            $"('{site}', 0, 'control', '2026-11-01', '2026-11-30', false)",
            $"('{site}', 1, 'triagehub', '2026-12-01', '2026-12-31', false)",
            $"('{site}', 2, 'triagehub', '2027-01-01', '2027-01-31', false)",
        });
        await Sql.ExecuteAsync(env.Database.Superuser,
            $"insert into trial.site_mode_period (site_id, period_index, planned_mode, planned_starts_on, planned_ends_on, is_synthetic) values {string.Join(", ", rows)}");
    }

    /// <summary>A desk, a nurse and a doctor at the site, signed in at <paramref name="at"/>.</summary>
    private async Task<Site> SiteAsync(Guid siteId, DateTimeOffset at)
    {
        env.Clock.Now = at.ToUniversalTime();
        return new Site(env, siteId, await SignedInAsync(siteId, "DEO", "desk"), await SignedInAsync(siteId, "Nurse"), await SignedInAsync(siteId, "Doctor"));
    }

    private async Task<Browser> SignedInAsync(Guid siteId, string role, string kind = "tablet")
    {
        var (browser, _) = await env.DeviceBrowserAsync(siteId, kind);
        var staff = await env.NewStaffAsync(role, siteId);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private async Task<Browser> CentralAsync()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync("Coordinator", null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(Now))).StatusCode);
        return browser;
    }

    internal sealed record Site(SessionEnvironment Env, Guid Id, Browser Desk, Browser Nurse, Browser Doctor)
    {
        /// <summary>Registers an arrival and triages it at <paramref name="at"/> (the clock set there, so it is not a late entry).</summary>
        public async Task TriageAsync(DateTimeOffset at, string suggested, string confirmed, string? code = null, string? note = null,
            string? legacyReason = null, JsonObject? inputs = null, string role = "Nurse", bool training = false, Browser? by = null, DateTimeOffset? receivedAt = null)
        {
            Env.Clock.Now = (receivedAt ?? at).ToUniversalTime();
            var (arrival, _) = await TriageTests.RegisterAsync(Desk);
            if (training)
            {
                await Sql.ExecuteAsync(Env.Database.Superuser, $"update registration.arrival set is_training = true where id = '{arrival}'");
            }

            var response = await TriageTests.PostAsync(by ?? (role == "Doctor" ? Doctor : Nurse), $"/api/v1/arrivals/{arrival}/triages",
                Triage(at, suggested, confirmed, code, note, legacyReason, inputs));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        /// <summary>
        /// Both offline (ADR 0015 B4): the tablet's stub triage reaches the server before the desk's registration. The table is
        /// append-only, so the merge adds a copy under the real arrival and keeps the stub's row.
        /// </summary>
        public async Task StubTriageMergedLateAsync(DateTimeOffset at, string suggested, string confirmed, string code)
        {
            Env.Clock.Now = at.ToUniversalTime();
            var token = $"D{Random.Shared.Next(100, 999)}-{Random.Shared.Next(1000, 9999)}";
            var stub = Guid.CreateVersion7();
            var triaged = await TriageTests.PostAsync(Nurse, $"/api/v1/arrivals/{stub}/triages", Triage(at, suggested, confirmed, code, stubToken: token));
            Assert.Equal(HttpStatusCode.Created, triaged.StatusCode);
            var registered = await Desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(more: new { token }), activity: true);
            Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
            var dispatcher = Env.Api.Services.GetRequiredService<TriageHub.BuildingBlocks.Platform.OutboxDispatcher>();
            while (await dispatcher.DispatchBatchAsync(CancellationToken.None) > 0)
            {
            }

            Assert.Equal(1L, await Sql.ScalarAsync<long>(Env.Database.Superuser,
                $"select count(*) from triage.triage where stub_arrival_id = '{stub}' and 'stub_merged_late' = any (validation_flags)"));
        }
    }

    internal static IEnumerable<string> FieldNames(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => FieldNames(p.Value).Prepend(p.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(FieldNames),
        _ => [],
    };
}
