using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Integration.Tests;

/// <summary>
/// AI0 (ADR 0029) against the real database: the suggestion ledger, the per-site feature switch and the daily token
/// budget. AI calls are planted as rows (the model is never reached: the live endpoint points at a closed port), so the
/// tests prove the database side: row-level security, append-only rows, and switches that take effect on the next call.
/// </summary>
public sealed class AiLedgerTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly Guid Site1 = SessionEnvironment.Site1;
    private static readonly Guid Site2 = SessionEnvironment.Site2;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Live mode with a model address nothing listens on: a call that got past the switch and the budget fails fast.</summary>
    private ApiFactory LiveApi() => env.Create(new Dictionary<string, string>
    {
        ["Ai:Mode"] = "Live",
        ["Ai:Endpoint"] = "http://127.0.0.1:1/v1/",
        ["Ai:ApiKey"] = "not-a-key",
        ["Ai:FeaturesOnByDefault"] = "true",
    });

    private async Task<Browser> SignedInAsync(string role, Guid site, ApiFactory? api = null) => (await StaffAsync(role, site, api)).Browser;

    private async Task<(Browser Browser, Guid StaffId)> StaffAsync(string role, Guid site, ApiFactory? api = null)
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, "desk", api);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return (browser, staff);
    }

    private async Task<Guid> PlantCallAsync(Guid site, string outcome = "suggested", Guid? staff = null, long tokens = 120)
    {
        var id = Guid.CreateVersion7();
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            insert into ai.call (id, site_id, staff_id, feature, prompt_version, model, outcome, attempts, input_tokens, output_tokens,
                                 estimated_cost_usd, started_at, duration_ms, fields)
            values ('{id}', '{site}', '{staff ?? Guid.CreateVersion7()}', 'voice-vitals', 'v1', 'test-model', '{outcome}', 1, {tokens}, 0,
                    0, '{env.Clock.GetUtcNow():O}', 900, array['heartRate', 'spo2'])
            """);
        return id;
    }

    private static Task<HttpResponseMessage> ReviewAsync(Browser browser, Guid callId, params (string Field, string Decision)[] fields) =>
        browser.PostAsync($"/api/v1/ai/calls/{callId}/reviews", new { fields = fields.Select(f => new { field = f.Field, decision = f.Decision }) });

    [Fact]
    public async Task Staff_record_each_suggested_field_once_and_managers_read_the_acceptance_rate()
    {
        var (nurse, nurseId) = await StaffAsync("Nurse", Site2);
        var first = await PlantCallAsync(Site2, staff: nurseId);
        var second = await PlantCallAsync(Site2, staff: nurseId);

        Assert.Equal(HttpStatusCode.Created, (await ReviewAsync(nurse, first, ("heartRate", "accepted"), ("spo2", "edited"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ReviewAsync(nurse, second, ("heartRate", "accepted"), ("spo2", "rejected"))).StatusCode);
        var again = await ReviewAsync(nurse, first, ("heartRate", "rejected"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("already_reviewed", await Browser.CodeAsync(again));

        var manager = await SignedInAsync("Admin", Site2);
        var response = await manager.SendAsync(HttpMethod.Get, "/api/v1/ai/acceptance?feature=voice-vitals&days=7", xsrf: false, activity: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var fields = (await Browser.JsonAsync(response)).GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("field").GetString()!);
        Assert.Equal(2, fields["heartRate"].GetProperty("accepted").GetInt32());
        Assert.Equal(1m, fields["heartRate"].GetProperty("acceptanceRate").GetDecimal());
        Assert.Equal(1, fields["spo2"].GetProperty("edited").GetInt32());
        Assert.Equal(1, fields["spo2"].GetProperty("rejected").GetInt32());
        Assert.Equal(0m, fields["spo2"].GetProperty("acceptanceRate").GetDecimal());

        Assert.Equal(HttpStatusCode.Forbidden, (await nurse.SendAsync(HttpMethod.Get, "/api/v1/ai/acceptance?feature=voice-vitals", xsrf: false, activity: true)).StatusCode);
    }

    [Fact]
    public async Task Another_sites_call_is_not_found_and_nothing_is_written()
    {
        var otherSite = await SignedInAsync("Nurse", Site2);
        var call = await PlantCallAsync(Site1);

        Assert.Equal(HttpStatusCode.NotFound, (await ReviewAsync(otherSite, call, ("heartRate", "accepted"))).StatusCode);
        Assert.Equal(0, await Sql.CountAsync(env.Database.Superuser, $"ai.suggestion_review where call_id = '{call}'"));
    }

    [Fact]
    public async Task Only_the_person_who_asked_reviews_the_suggestion()
    {
        var (_, askedBy) = await StaffAsync("Nurse", Site1);
        var colleague = await SignedInAsync("Nurse", Site1);
        var call = await PlantCallAsync(Site1, staff: askedBy);

        var response = await ReviewAsync(colleague, call, ("heartRate", "accepted"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("not_your_call", await Browser.CodeAsync(response));
    }

    [Fact]
    public async Task Only_fields_the_call_suggested_and_only_calls_that_suggested_something_can_be_reviewed()
    {
        var (nurse, nurseId) = await StaffAsync("Nurse", Site1);
        var suggested = await PlantCallAsync(Site1, staff: nurseId);
        var fallback = await PlantCallAsync(Site1, "fallback", staff: nurseId);

        Assert.Equal(HttpStatusCode.BadRequest, (await ReviewAsync(nurse, suggested, ("triageZone", "accepted"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReviewAsync(nurse, suggested, ("gcs", "accepted"))).StatusCode); // in the schema, not suggested
        Assert.Equal(HttpStatusCode.BadRequest, (await ReviewAsync(nurse, suggested, ("heartRate", "maybe"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReviewAsync(nurse, suggested, ("heartRate", "accepted"), ("heartRate", "rejected"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ReviewAsync(nurse, fallback, ("heartRate", "accepted"))).StatusCode);
    }

    [Fact]
    public async Task The_call_log_and_the_ledger_are_append_only_for_the_runtime_roles()
    {
        var call = await PlantCallAsync(Site1);

        foreach (var connection in new[] { env.Database.App, env.Database.System })
        {
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ExecuteAsync(connection, $"update ai.call set outcome = 'off' where id = '{call}'"));
            Assert.Equal("42501", error.SqlState);
            error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ExecuteAsync(connection, "delete from ai.suggestion_review"));
            Assert.Equal("42501", error.SqlState);
        }
    }

    [Fact]
    public async Task A_site_admin_switches_a_feature_off_and_the_next_call_is_off_without_a_restart()
    {
        await using var api = LiveApi();
        var admin = await SignedInAsync("Admin", Site2, api);
        var nurse = await SignedInAsync("Nurse", Site2, api);
        var staff = Guid.CreateVersion7();

        Assert.Equal(HttpStatusCode.Forbidden, (await nurse.SendAsync(HttpMethod.Put, "/api/v1/ai/features/voice-vitals", new { enabled = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.SendAsync(HttpMethod.Put, "/api/v1/ai/features/voice-vitals", new { enabled = false, reason = "Ravi Planted complained" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(HttpMethod.Put, "/api/v1/ai/features/voice-vitals", new { enabled = false, reason = "evaluation" })).StatusCode);

        var features = await Browser.JsonAsync(await nurse.SendAsync(HttpMethod.Get, "/api/v1/ai/features", xsrf: false, activity: true));
        Assert.False(features.GetProperty("features")[0].GetProperty("enabled").GetBoolean());
        var off = await SuggestAsync(api, Site2, staff);
        Assert.Equal(AiOutcome.Off, off.Result.Outcome);
        Assert.Equal("off", off.Recorded);

        Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(HttpMethod.Put, "/api/v1/ai/features/voice-vitals", new { enabled = true })).StatusCode);
        var on = await SuggestAsync(api, Site2, staff);
        Assert.Equal(AiOutcome.Fallback, on.Result.Outcome); // past the switch; the closed model port gives "enter by hand"
        Assert.Equal("fallback", on.Recorded);
    }

    [Fact]
    public async Task A_person_over_todays_token_budget_gets_over_budget_before_any_model_call()
    {
        await using var api = LiveApi();
        var staff = Guid.CreateVersion7();
        await PlantCallAsync(Site1, staff: staff, tokens: 20_000);

        var result = await SuggestAsync(api, Site1, staff);

        Assert.Equal(AiOutcome.OverBudget, result.Result.Outcome);
        Assert.Equal(AiResult.OverBudgetMessage, result.Result.Message);
        Assert.Equal("over_budget", result.Recorded);
    }

    [Fact]
    public async Task The_hosted_demo_mode_replays_recorded_answers_with_no_key()
    {
        await using var api = env.Create(new Dictionary<string, string> { ["Ai:Mode"] = "Replay", ["Ai:FeaturesOnByDefault"] = "true" });

        var (result, recorded) = await SuggestAsync(api, Site1, Guid.CreateVersion7(), "pulse one twelve, BP one forty by ninety, sats ninety four");

        Assert.Equal(AiOutcome.Suggested, result.Outcome);
        Assert.Equal(112, result.Fields!["heartRate"]!["value"]!.GetValue<int>());
        Assert.Equal("suggested", recorded);
    }

    /// <summary>
    /// Calls the gateway the way a feature endpoint will, inside a site-scoped request transaction, and then rolls that
    /// transaction back: the call row is written in a transaction of its own, so it survives a feature that fails.
    /// </summary>
    private async Task<(AiResult Result, string? Recorded)> SuggestAsync(ApiFactory api, Guid site, Guid staff, string input = "pulse one twelve")
    {
        AiResult result;
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
            await transaction.BeginAsync(Cancel);
            await transaction.ApplyScopeAsync(SiteScope.Site(site), Cancel);
            result = await scope.ServiceProvider.GetRequiredService<IAiGateway>()
                .SuggestAsync(new AiRequest(AiFeatures.VoiceVitals, input, new AiCaller(staff, site)), Cancel);
        }

        var recorded = await Sql.ScalarAsync<string?>(env.Database.Superuser, $"select outcome from ai.call where id = '{result.CallId}'");
        return (result, recorded);
    }
}
