using System.Net;
using System.Text.Json;
using static TriageHub.Integration.Tests.TriageTests;

namespace TriageHub.Integration.Tests;

/// <summary>S19 (ADR 0037): two triages written apart keep the more urgent zone until a person has looked; every conflict is resolved once, by the right role.</summary>
public sealed class SyncConflictTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly Guid Site1 = SessionEnvironment.Site1;

    [Fact]
    public async Task A_red_written_offline_does_not_disappear_behind_a_later_green_and_a_new_triage_ends_the_conflict()
    {
        var (desk, near, away) = (await StaffAsync("DEO", "desk"), await StaffAsync("Nurse"), await StaffAsync("Nurse"));
        var (arrival, token) = await RegisterAsync(desk);
        await GreenAsync(near, arrival, minutesAgo: 0);

        var late = await RedAsync(away, arrival, minutesAgo: 6);
        Assert.Contains("zone_conflict", late.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("red", await ZoneAsync(arrival));

        var item = await OpenAsync(near, arrival);
        Assert.Equal(("zone_conflict", token, "green", "red", "red"), (Text(item, "kind"), Text(item, "token"),
            Text(item.GetProperty("first"), "zone"), Text(item.GetProperty("second"), "zone"), Text(item, "heldZone")));
        Assert.Contains("zone_conflict", await AlertAsync(near, arrival));

        // A third offline triage from before cannot be the look at the patient that the conflict asks for.
        await GreenAsync(await StaffAsync("Nurse"), arrival, minutesAgo: 1);
        Assert.Equal("red", await ZoneAsync(arrival));

        env.Clock.Now = env.Clock.Now.AddMinutes(1);
        await GreenAsync(near, arrival, minutesAgo: 0);
        Assert.Equal("green", await ZoneAsync(arrival));
        Assert.Equal("retriaged", await env.ScalarAsync($"select outcome from platform.sync_conflict where arrival_id = '{arrival}' and kind = 'zone_conflict'"));
        Assert.DoesNotContain("zone_conflict", await AlertAsync(near, arrival));
    }

    [Fact]
    public async Task A_later_green_written_offline_does_not_lower_a_red_its_nurse_never_saw()
    {
        var (desk, near, away) = (await StaffAsync("DEO", "desk"), await StaffAsync("Nurse"), await StaffAsync("Nurse"));
        var (arrival, _) = await RegisterAsync(desk);
        var before = env.Clock.Now.AddMinutes(-1);
        await RedAsync(near, arrival, minutesAgo: 0);
        env.Clock.Now = env.Clock.Now.AddMinutes(4);

        // Triaged 3 minutes ago; the tablet last heard from the server before the Red was there.
        await GreenAsync(away, arrival, minutesAgo: 3, dataAsOf: before);
        Assert.Equal("red", await ZoneAsync(arrival));

        var id = Text(await OpenAsync(near, arrival), "id");
        Assert.Equal(HttpStatusCode.Forbidden, (await ResolveAsync(desk, id, new { outcome = "kept_urgent" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ResolveAsync(near, id, new { outcome = "kept_urgent" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ResolveAsync(near, id, new { outcome = "kept_urgent" })).StatusCode);
        Assert.Equal("red", await ZoneAsync(arrival));
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from audit.audit_log where action = 'sync_conflict.resolved' and entity_id = '{id}' and after->>'outcome' = 'kept_urgent'"));
    }

    [Fact]
    public async Task A_short_gap_counts_when_the_tablet_says_it_was_out_of_contact()
    {
        var (desk, near, away) = (await StaffAsync("DEO", "desk"), await StaffAsync("Nurse"), await StaffAsync("Nurse"));
        var (arrival, _) = await RegisterAsync(desk);
        var lost = env.Clock.Now.AddSeconds(-30);
        await RedAsync(near, arrival, 0);
        env.Clock.Now = env.Clock.Now.AddSeconds(30);

        await GreenAsync(away, arrival, 0, dataAsOf: lost);

        Assert.Equal("red", await ZoneAsync(arrival));
        Assert.Contains("zone_conflict", await AlertAsync(near, arrival));
    }

    [Fact]
    public async Task After_a_nurse_has_looked_an_older_green_cannot_lower_the_zone_and_a_new_one_can()
    {
        var (desk, near, away) = (await StaffAsync("DEO", "desk"), await StaffAsync("Nurse"), await StaffAsync("Nurse"));
        var (arrival, _) = await RegisterAsync(desk);
        await GreenAsync(near, arrival, 0);
        await RedAsync(away, arrival, 6);
        env.Clock.Now = env.Clock.Now.AddMinutes(4);
        await ResolveAsync(near, Text(await OpenAsync(near, arrival), "id"), new { outcome = "kept_urgent" });

        // From the tablet of the first Green, written after it and before the look.
        await GreenAsync(near, arrival, 3);
        Assert.Equal("red", await ZoneAsync(arrival));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from platform.sync_conflict where arrival_id = '{arrival}' and status = 'open'"));

        env.Clock.Now = env.Clock.Now.AddSeconds(10);
        await GreenAsync(near, arrival, 0);
        Assert.Equal("green", await ZoneAsync(arrival));
    }

    [Fact]
    public async Task A_red_on_a_wrong_slip_can_be_linked_to_a_patient_someone_triaged_green_meanwhile()
    {
        var (desk, near, away) = (await StaffAsync("DEO", "desk"), await StaffAsync("Nurse"), await StaffAsync("Nurse"));
        var (arrival, _) = await RegisterAsync(desk);
        await PostAsync(away, $"/api/v1/arrivals/{Guid.CreateVersion7()}/triages",
            Triage(env.Clock.Now.AddMinutes(-1), "red", "red", Inputs(i => i["heartRate"] = 130), stubToken: "Q7-88"));
        await GreenAsync(near, arrival, 0);

        var list = await ListAsync(near);
        Assert.Equal("green", Text(list.GetProperty("waiting").EnumerateArray().Single(a => a.GetProperty("arrivalId").GetGuid() == arrival), "zone"));
        var id = Text(list.GetProperty("items").EnumerateArray().Single(i => Text(i, "token") == "Q7-88"), "id");
        Assert.Equal(HttpStatusCode.NoContent, (await ResolveAsync(near, id, new { outcome = "linked", arrivalId = arrival })).StatusCode);

        Assert.Equal("red", await ZoneAsync(arrival));
        Assert.Contains("zone_conflict", await AlertAsync(near, arrival));
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from platform.outbox where type = 'TriageAlert' and payload->>'arrivalId' = '{arrival}' and payload->'reasons' ? 'zone_conflict'"));
    }

    [Fact]
    public async Task The_list_names_the_zone_on_the_board_now_and_the_visit_takes_its_conflict_with_it()
    {
        var (desk, near, away, doctor) = (await StaffAsync("DEO", "desk"), await StaffAsync("Nurse"), await StaffAsync("Nurse"), await StaffAsync("Doctor", "workstation"));
        var (arrival, _) = await RegisterAsync(desk);
        await GreenAsync(near, arrival, 0);
        await TriageAsync(away, arrival, 6, "yellow", null);
        Assert.Equal("yellow", Text(await OpenAsync(near, arrival), "heldZone"));
        await RedAsync(await StaffAsync("Nurse"), arrival, 5);
        var item = await OpenAsync(near, arrival);
        Assert.Equal(("red", "red"), (Text(item, "heldZone"), Text(item.GetProperty("third"), "zone")));

        await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "absconded" });
        Assert.Equal("visit_ended", await env.ScalarAsync($"select outcome from platform.sync_conflict where arrival_id = '{arrival}' and kind = 'zone_conflict'"));
    }

    [Theory]
    [InlineData("knew the red")]
    [InlineData("same tablet")]
    [InlineData("more urgent and later")]
    public async Task An_ordinary_re_triage_is_no_conflict(string situation)
    {
        var (desk, near, away) = (await StaffAsync("DEO", "desk"), await StaffAsync("Nurse"), await StaffAsync("Nurse"));
        var (arrival, _) = await RegisterAsync(desk);
        await (situation == "more urgent and later" ? GreenAsync(near, arrival, 0) : RedAsync(near, arrival, 0));
        var known = env.Clock.Now;
        env.Clock.Now = env.Clock.Now.AddMinutes(4);
        await (situation switch
        {
            "knew the red" => GreenAsync(away, arrival, 3, dataAsOf: known.AddSeconds(1)),
            "same tablet" => GreenAsync(near, arrival, 3, dataAsOf: known.AddMinutes(-1)),
            _ => RedAsync(away, arrival, 3),
        });

        Assert.Equal(situation == "more urgent and later" ? "red" : "green", await ZoneAsync(arrival));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from platform.sync_conflict where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_triage_with_no_patient_is_linked_to_one_by_hand_and_only_once()
    {
        var (desk, nurse) = (await StaffAsync("DEO", "desk"), await StaffAsync("Nurse"));
        var (arrival, _) = await RegisterAsync(desk);
        var stub = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(nurse, $"/api/v1/arrivals/{stub}/triages",
            Triage(env.Clock.Now, "red", "red", Inputs(i => i["heartRate"] = 130), stubToken: "Q7-77"))).StatusCode);

        var list = await ListAsync(desk);
        var id = Text(list.GetProperty("items").EnumerateArray().Single(i => Text(i, "token") == "Q7-77"), "id");
        Assert.Contains(arrival, list.GetProperty("waiting").EnumerateArray().Select(a => a.GetProperty("arrivalId").GetGuid()));
        Assert.Equal("arrival_required", await Browser.CodeAsync(await ResolveAsync(desk, id, new { outcome = "linked" })));

        var both = await Task.WhenAll(ResolveAsync(desk, id, new { outcome = "linked", arrivalId = arrival }), ResolveAsync(nurse, id, new { outcome = "linked", arrivalId = arrival }));
        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], both.Select(r => r.StatusCode).Order());
        Assert.Equal("red", await ZoneAsync(arrival));
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from triage.triage where arrival_id = '{arrival}' and stub_arrival_id = '{stub}' and 'stub_linked_by_hand' = any (validation_flags)"));
    }

    [Fact]
    public async Task A_doctor_closes_a_second_disposition_and_the_first_stays_on_the_record()
    {
        var (desk, nurse, one, two) = (await StaffAsync("DEO", "desk"), await StaffAsync("Nurse"), await StaffAsync("Doctor", "workstation"), await StaffAsync("Doctor", "workstation"));
        var (arrival, _) = await RegisterAsync(desk);
        await PostAsync(one, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "admitted_ward" });
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(two, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "discharged" })).StatusCode);

        var item = await OpenAsync(nurse, arrival);
        Assert.Equal(("admitted_ward", "discharged", 0), (Text(item.GetProperty("first"), "disposition"), Text(item.GetProperty("second"), "disposition"), item.GetProperty("choices").GetArrayLength()));
        var id = Text(item, "id");
        Assert.Equal(HttpStatusCode.Forbidden, (await ResolveAsync(nurse, id, new { outcome = "first_stands" })).StatusCode);
        Assert.Equal("note_required", await Browser.CodeAsync(await ResolveAsync(one, id, new { outcome = "second_right", note = " " })));
        Assert.Equal("invalid_outcome", await Browser.CodeAsync(await ResolveAsync(one, id, new { outcome = "linked" })));
        Assert.Equal(HttpStatusCode.NoContent, (await ResolveAsync(one, id, new { outcome = "second_right", note = "The bed was cancelled" })).StatusCode);
        Assert.Equal("admitted_ward", await env.ScalarAsync($"select kind from triage.disposition where arrival_id = '{arrival}'"));
        Assert.Equal("0", await env.ScalarAsync("select count(*) from audit.audit_log where after::text like '%bed was cancelled%'"));
    }

    [Fact]
    public async Task Another_site_sees_nothing_and_the_database_keeps_a_resolved_conflict_as_it_is()
    {
        var (desk, near, away) = (await StaffAsync("DEO", "desk"), await StaffAsync("Nurse"), await StaffAsync("Nurse"));
        var (arrival, _) = await RegisterAsync(desk);
        await GreenAsync(near, arrival, 0);
        await RedAsync(away, arrival, 6);
        var id = Text(await OpenAsync(near, arrival), "id");

        var (elsewhere, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site2, "tablet");
        await elsewhere.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync("Nurse", SessionEnvironment.Site2)));
        Assert.DoesNotContain(id!, (await ListAsync(elsewhere)).GetRawText());
        Assert.Equal(HttpStatusCode.NotFound, (await ResolveAsync(elsewhere, id, new { outcome = "kept_urgent" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await env.CentralAsync("PI")).GetAsync("/api/v1/sync-conflicts")).StatusCode);

        foreach (var change in new[] { "payload = '{}', status = 'resolved'", "status = 'resolved', kind = 'stub_merge'", "outcome = 'x'" })
        {
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ExecuteAsync(env.Database.Superuser, $"update platform.sync_conflict set {change} where id = '{id}'"));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await ResolveAsync(near, id, new { outcome = "kept_urgent" })).StatusCode);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ExecuteAsync(env.Database.Superuser, $"update platform.sync_conflict set status = 'open' where id = '{id}'"));
    }

    private async Task<Browser> StaffAsync(string role, string kind = "tablet")
    {
        var (browser, _) = await env.DeviceBrowserAsync(Site1, kind);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync(role, Site1)))).StatusCode);
        return browser;
    }

    private Task<JsonElement> GreenAsync(Browser nurse, Guid arrival, int minutesAgo, DateTimeOffset? dataAsOf = null) => TriageAsync(nurse, arrival, minutesAgo, "green", dataAsOf);

    private Task<JsonElement> RedAsync(Browser nurse, Guid arrival, int minutesAgo) => TriageAsync(nurse, arrival, minutesAgo, "red", null);

    private async Task<JsonElement> TriageAsync(Browser nurse, Guid arrival, int minutesAgo, string zone, DateTimeOffset? dataAsOf)
    {
        var body = JsonSerializer.SerializeToNode(Triage(env.Clock.Now.AddMinutes(-minutesAgo), zone, zone, Inputs(i => i["heartRate"] = zone switch { "red" => 130, "yellow" => 115, _ => 80 })))!;
        body["dataAsOf"] = dataAsOf;
        var response = await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    private Task<string> ZoneAsync(Guid arrival) => env.ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'");

    private static async Task<JsonElement> ListAsync(Browser browser) => await Browser.JsonAsync(await browser.GetAsync("/api/v1/sync-conflicts"));

    private static async Task<JsonElement> OpenAsync(Browser browser, Guid arrival) => (await ListAsync(browser)).GetProperty("items").EnumerateArray()
        .Single(i => i.GetProperty("arrivalId").ValueKind == JsonValueKind.String && i.GetProperty("arrivalId").GetGuid() == arrival && i.GetProperty("resolvedAt").ValueKind == JsonValueKind.Null);

    private static async Task<string> AlertAsync(Browser browser, Guid arrival) => (await Browser.JsonAsync(await browser.GetAsync("/api/v1/board"))).GetProperty("items").EnumerateArray()
        .Single(i => i.GetProperty("arrivalId").GetGuid() == arrival).GetProperty("alert").GetRawText();

    private static Task<HttpResponseMessage> ResolveAsync(Browser browser, string? id, object body) => browser.PostAsync($"/api/v1/sync-conflicts/{id}/resolve", body);

    private static string? Text(JsonElement element, string name) => element.GetProperty(name).GetString();
}
