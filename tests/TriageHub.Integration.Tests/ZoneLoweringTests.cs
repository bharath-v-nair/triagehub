using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TriageHub.Integration.Tests;

/// <summary>
/// ADR 0023: raising a zone needs no reason; lowering needs a reason code; only a Doctor may lower Red. A Nurse's lowering
/// of Red that still arrives is stored as entered, but the board zone stays Red, flagged and alerted (fail safe).
/// "Incomplete" counts as Yellow. Every test makes its own arrival and staff.
/// </summary>
public sealed class ZoneLoweringTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static object Triage(DateTimeOffset at, string suggested, string confirmed, string? code = null, string? note = null, string? legacyReason = null,
        JsonObject? inputs = null) => new
        {
            performedAt = at,
            ruleVersionId = TriageTests.RuleV1,
            inputs = inputs ?? TriageTests.Inputs(),
            suggestedZone = suggested,
            firedRules = Array.Empty<string>(),
            confirmedZone = confirmed,
            overrideReasonCode = code,
            overrideNote = note,
            overrideReason = legacyReason,
        };

    private async Task<Browser> SignedInAsync(string role, string kind = "tablet")
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, kind);
        var staff = await env.NewStaffAsync(role, SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private async Task<(Guid Arrival, JsonElement Triage)> TriageAsync(string role, object body)
    {
        var desk = await SignedInAsync("DEO", "desk");
        var triager = await SignedInAsync(role);
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        var response = await TriageTests.PostAsync(triager, $"/api/v1/arrivals/{arrival}/triages", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (arrival, await Browser.JsonAsync(response));
    }

    private Task<string> ScalarAsync(string sql) => env.ScalarAsync(sql);

    private static string[] Flags(JsonElement triage) => [.. triage.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()!)];

    private Task<string> StoredAsync(JsonElement triage) => ScalarAsync(
        $"select confirmed_zone || '|' || coalesce(override_reason_code, '-') || '|' || coalesce(override_note, '-') from triage.triage where id = '{triage.GetProperty("triageId").GetGuid()}'");

    private Task<string> BoardZoneAsync(Guid arrival) => ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'");

    [Fact]
    public async Task A_nurses_lowering_of_red_is_stored_as_entered_but_the_board_zone_stays_red_flagged_and_alerted()
    {
        var (arrival, triage) = await TriageAsync("Nurse",
            Triage(env.Clock.Now, "red", "yellow", "clinical_judgement", "Settled on rest", inputs: TriageTests.Inputs(i => i["heartRate"] = 130)));

        Assert.Equal("yellow|clinical_judgement|Settled on rest", await StoredAsync(triage));
        Assert.Contains("red_lowered_without_doctor", Flags(triage));
        Assert.Equal("red", triage.GetProperty("boardZone").GetString());
        Assert.Equal("red", await BoardZoneAsync(arrival));
        Assert.Equal("1", await ScalarAsync(
            $"select count(*) from platform.outbox where type = 'TriageAlert' and entity_id = '{arrival}' and payload::text like '%red_lowered_without_doctor%'"));
    }

    [Fact]
    public async Task A_doctor_may_lower_red_with_a_reason_and_the_board_follows()
    {
        var (arrival, triage) = await TriageAsync("Doctor",
            Triage(env.Clock.Now, "red", "yellow", "doctor_advised", inputs: TriageTests.Inputs(i => i["heartRate"] = 130)));

        Assert.Equal("yellow|doctor_advised|-", await StoredAsync(triage));
        Assert.DoesNotContain("red_lowered_without_doctor", Flags(triage));
        Assert.Equal("yellow", await BoardZoneAsync(arrival));
    }

    [Fact]
    public async Task A_nurse_may_lower_yellow_to_green_with_a_reason_code()
    {
        var (arrival, triage) = await TriageAsync("Nurse", Triage(env.Clock.Now, "yellow", "green", "remeasured_normal", "  Second reading 96%  "));

        Assert.Equal("green|remeasured_normal|Second reading 96%", await StoredAsync(triage));
        Assert.DoesNotContain("override_reason_missing", Flags(triage));
        Assert.Equal("green", await BoardZoneAsync(arrival));
    }

    [Fact]
    public async Task Raising_a_zone_needs_no_reason()
    {
        var (arrival, triage) = await TriageAsync("Nurse", Triage(env.Clock.Now, "green", "red"));

        Assert.Equal("red|-|-", await StoredAsync(triage));
        Assert.DoesNotContain("override_reason_missing", Flags(triage));
        Assert.Equal("red", await BoardZoneAsync(arrival));
    }

    [Theory]
    [InlineData("red")]
    [InlineData("yellow")]
    public async Task Choosing_red_or_yellow_on_an_incomplete_suggestion_is_raising(string confirmed)
    {
        var (_, triage) = await TriageAsync("Nurse", Triage(env.Clock.Now, "incomplete", confirmed));

        Assert.Equal($"{confirmed}|-|-", await StoredAsync(triage));
        Assert.DoesNotContain("override_reason_missing", Flags(triage));
    }

    [Fact]
    public async Task Choosing_green_on_an_incomplete_suggestion_is_lowering_and_without_a_reason_is_kept_as_other_and_flagged()
    {
        var (arrival, triage) = await TriageAsync("Nurse", Triage(env.Clock.Now, "incomplete", "green"));

        Assert.Equal("green|other|-", await StoredAsync(triage));
        Assert.Contains("override_reason_missing", Flags(triage));
        Assert.Equal("green", await BoardZoneAsync(arrival));
    }

    [Theory]
    [InlineData("Re-measured: settled", "remeasured_normal|settled")]
    [InlineData("Known baseline", "normal_for_patient|-")]
    [InlineData("Clinical judgement: looks well", "clinical_judgement|looks well")]
    [InlineData("Walked in, chatting", "other|Walked in, chatting")]
    public async Task An_older_apps_reason_text_is_stored_as_a_code_and_a_note(string legacy, string expected)
    {
        var (_, triage) = await TriageAsync("Nurse", Triage(env.Clock.Now, "yellow", "green", legacyReason: legacy));

        Assert.Equal($"green|{expected}", await StoredAsync(triage));
        Assert.DoesNotContain("override_reason_missing", Flags(triage));
    }

    [Fact]
    public async Task An_unknown_reason_code_is_kept_as_other_and_flagged_never_rejected()
    {
        var (_, triage) = await TriageAsync("Nurse", Triage(env.Clock.Now, "yellow", "green", "felt_like_it", "note kept"));

        Assert.Equal("green|other|note kept", await StoredAsync(triage));
        Assert.Contains("override_reason_missing", Flags(triage));
    }
}
