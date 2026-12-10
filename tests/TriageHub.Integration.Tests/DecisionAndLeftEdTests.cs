using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Step W9 (ADR 0025): the doctor's disposition is the decision; a separate Left ED record (nurse or doctor) closes the
/// arrival. Until then the patient stays on every board with the decision and its time, so the boarding clock runs. Fail safe:
/// Left ED needs a decision first, a decided patient keeps the re-triage timer, and a later triage never turns Black back.
/// </summary>
public sealed class DecisionAndLeftEdTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private async Task<Browser> SignedInAsync(string role, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, kind);
        var staff = await env.NewStaffAsync(role, SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private static Task<HttpResponseMessage> Post(Browser browser, string path, object body) => TriageTests.PostAsync(browser, path, body);

    private static async Task<JsonElement?> BoardItemAsync(Browser browser, Guid arrival)
    {
        var body = await Browser.JsonAsync(await browser.SendAsync(HttpMethod.Get, "/api/v1/board", activity: true));
        return body.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("arrivalId").GetGuid() == arrival).Select(i => (JsonElement?)i.Clone()).FirstOrDefault();
    }

    private Task<string> ScalarAsync(string sql) => env.ScalarAsync(sql);

    private async Task<(Browser Desk, Browser Nurse, Browser Doctor)> StaffAsync() =>
        (await SignedInAsync("DEO"), await SignedInAsync("Nurse", "tablet"), await SignedInAsync("Doctor"));

    [Fact]
    public async Task A_decision_keeps_the_patient_on_the_board_until_a_nurse_records_left_ed()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        Assert.Equal(HttpStatusCode.Created, (await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now, "yellow", "yellow"))).StatusCode);
        var decidedAt = env.Clock.Now.AddMinutes(-119);

        var decision = await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "admitted_ward", performedAt = decidedAt });

        Assert.Equal(HttpStatusCode.Created, decision.StatusCode);
        Assert.Equal("decided", (await Browser.JsonAsync(decision)).GetProperty("status").GetString());
        var row = (await BoardItemAsync(nurse, arrival))!.Value;
        Assert.Equal("decided", row.GetProperty("status").GetString());
        Assert.Equal("yellow", row.GetProperty("zone").GetString());
        Assert.Equal("admitted_ward", row.GetProperty("decision").GetProperty("kind").GetString());
        Assert.Equal(decidedAt.ToUnixTimeSeconds(), row.GetProperty("decision").GetProperty("at").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal("", await ScalarAsync($"select arrival_id from triage.ed_exit where arrival_id = '{arrival}'"));

        var left = await Post(nurse, $"/api/v1/arrivals/{arrival}/left-ed", new { });

        Assert.Equal(HttpStatusCode.Created, left.StatusCode);
        Assert.Null(await BoardItemAsync(nurse, arrival));
        Assert.Equal("closed|closed", await ScalarAsync($"select status || '|' || stage from triage.arrival_state where arrival_id = '{arrival}'"));
        // The boarding clock: decision to Left ED.
        Assert.Equal("119", await ScalarAsync($"select (extract(epoch from e.at - d.at) / 60)::int from triage.ed_exit e join triage.disposition d using (arrival_id) where arrival_id = '{arrival}'"));
        Assert.Equal("Nurse", await ScalarAsync($"select recorded_by_role from triage.ed_exit where arrival_id = '{arrival}'"));
        Assert.Equal("1", await ScalarAsync($"select count(*) from platform.outbox where type = 'LeftEd' and entity_id = '{arrival}'"));
    }

    [Fact]
    public async Task Left_ed_needs_a_decision_first_is_once_only_and_never_by_the_desk()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);

        var early = await Post(nurse, $"/api/v1/arrivals/{arrival}/left-ed", new { });
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("decision_required", (await Browser.JsonAsync(early)).GetProperty("code").GetString());
        Assert.NotNull(await BoardItemAsync(nurse, arrival));

        await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "discharged" });
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(desk, $"/api/v1/arrivals/{arrival}/left-ed", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(nurse, $"/api/v1/arrivals/{Guid.CreateVersion7()}/left-ed", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Post(doctor, $"/api/v1/arrivals/{arrival}/left-ed", new { })).StatusCode);
        var again = await Post(nurse, $"/api/v1/arrivals/{arrival}/left-ed", new { });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("left_ed_exists", (await Browser.JsonAsync(again)).GetProperty("code").GetString());
        Assert.Equal("Doctor", await ScalarAsync($"select recorded_by_role from triage.ed_exit where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_doctor_contact_entered_after_the_decision_keeps_the_stage_decided()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now));
        await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "discharged" });

        await Post(doctor, $"/api/v1/arrivals/{arrival}/seen", new { });

        Assert.Equal("decided|decided", await ScalarAsync($"select status || '|' || stage from triage.arrival_state where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_left_ed_time_before_the_decision_is_kept_at_the_decision_and_flagged()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "referred_higher_centre" });

        await Post(nurse, $"/api/v1/arrivals/{arrival}/left-ed", new { performedAt = env.Clock.Now.AddMinutes(-30) });

        Assert.Equal("0|true", await ScalarAsync(
            $"select extract(epoch from e.at - d.at)::int || '|' || ('left_before_decision' = any(e.validation_flags)) from triage.ed_exit e join triage.disposition d using (arrival_id) where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task Absconded_is_decision_and_left_ed_at_once()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);

        var decision = await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "absconded" });

        Assert.Equal("closed", (await Browser.JsonAsync(decision)).GetProperty("status").GetString());
        Assert.Null(await BoardItemAsync(nurse, arrival));
        Assert.Equal("0|Doctor", await ScalarAsync(
            $"select extract(epoch from e.at - d.at)::int || '|' || e.recorded_by_role from triage.ed_exit e join triage.disposition d using (arrival_id) where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_decided_patient_keeps_the_retriage_timer_and_a_retriage_raises_no_alert()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now));
        await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "admitted_icu" });

        Assert.NotEqual("", await ScalarAsync($"select next_retriage_due_at from triage.arrival_state where arrival_id = '{arrival}'"));
        var retriage = await Browser.JsonAsync(await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now.AddSeconds(1))));

        Assert.DoesNotContain("after_disposition", retriage.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("decided", (await BoardItemAsync(nurse, arrival))!.Value.GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_death_decision_stops_the_timer_stays_black_after_a_triage_and_stays_until_left_ed()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now, "red", "red", TriageTests.Inputs(i => i["heartRate"] = 130)));
        await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "died_in_ed" });

        var late = await Browser.JsonAsync(await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now.AddSeconds(1))));

        Assert.Contains("after_disposition", late.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("black|decided|", await ScalarAsync($"select current_zone || '|' || status || '|' || coalesce(next_retriage_due_at::text, '') from triage.arrival_state where arrival_id = '{arrival}'"));
        var row = (await BoardItemAsync(nurse, arrival))!.Value;
        Assert.Equal("on_time", row.GetProperty("timerState").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("nextRetriageDueAt").ValueKind);
        Assert.Equal(HttpStatusCode.Created, (await Post(nurse, $"/api/v1/arrivals/{arrival}/left-ed", new { })).StatusCode);
        Assert.Null(await BoardItemAsync(nurse, arrival));
    }

    [Fact]
    public async Task The_arrival_detail_gives_the_decision_time_and_the_left_ed_time()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "lama_dama" });

        async Task<JsonElement> DetailAsync() => await Browser.JsonAsync(await nurse.SendAsync(HttpMethod.Get, $"/api/v1/arrivals/{arrival}", activity: true));
        var decided = await DetailAsync();
        await Post(nurse, $"/api/v1/arrivals/{arrival}/left-ed", new { });
        var left = await DetailAsync();

        Assert.Equal("lama_dama", decided.GetProperty("disposition").GetString());
        Assert.Equal(JsonValueKind.String, decided.GetProperty("decidedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, decided.GetProperty("leftEdAt").ValueKind);
        Assert.Equal("decided", decided.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, left.GetProperty("leftEdAt").ValueKind);
        Assert.Equal("closed", left.GetProperty("status").GetString());
    }
}

/// <summary>ADR 0025 §8: every disposition recorded before W9 was a combined decision and exit; the migration gives each its Left ED row.</summary>
public sealed class DecisionAndLeftEdMigrationTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Every_earlier_disposition_gets_a_left_ed_row_at_its_own_time()
    {
        var database = await postgres.CreateDatabaseAsync("w9", migrateAndSeed: false);
        var owner = database.Owner;
        await Migrations.UpAsync(owner);
        var triage = Migrations.Modules().Single(m => m.ContextType.Name == "TriageDbContext");
        await using (var context = triage.CreateForMigrations(owner))
        {
            await context.GetService<IMigrator>().MigrateAsync("20261209154723_LoweringRateIndex", TestContext.Current.CancellationToken);
        }

        var (arrival, doctor, site) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await Sql.ExecuteAsync(database.Superuser, $"""
            insert into triage.disposition (arrival_id, site_id, kind, at, received_at, doctor_id, validation_flags)
            values ('{arrival}', '{site}', 'admitted_ward', '2026-11-01T10:00:00Z', '2026-11-01T10:00:05Z', '{doctor}', array[]::text[]);
            """);

        await Migrations.UpAsync(owner);

        Assert.Equal($"2026-11-01 10:00:00+00|{doctor}|Doctor|{{migrated_combined_disposition}}", await Sql.ScalarAsync<string>(database.Superuser,
            $"select (at at time zone 'UTC')::text || '+00|' || recorded_by || '|' || recorded_by_role || '|' || validation_flags::text from triage.ed_exit where arrival_id = '{arrival}'"));
    }
}
