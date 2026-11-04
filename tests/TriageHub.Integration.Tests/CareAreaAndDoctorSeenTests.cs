using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Step U6a (ADR 0020 §2, §3, §5): the care-area setting on devices, the cross-area attention count (hazard H26), first
/// doctor contact recorded by a nurse for a named doctor with corrections by amendment (H27, H28), and the re-triage remark.
/// Fail safe throughout: an entry that cannot be trusted is kept with a flag and leaves the arrival "not seen".
/// Every test makes its own arrivals, devices and staff.
/// </summary>
public sealed class CareAreaAndDoctorSeenTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly Guid Site1 = SessionEnvironment.Site1;
    private static readonly Guid Site2 = SessionEnvironment.Site2;

    // ---- helpers --------------------------------------------------------------------------------------------------

    private async Task<Browser> CentralAdminAsync()
    {
        var (browser, _) = await env.DeviceBrowserAsync(Site1, "laptop");
        var staff = await env.NewStaffAsync("Admin", null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await browser.PostAsync("/api/v1/session", new
        {
            userName = SessionEnvironment.UserName(staff),
            password = SessionEnvironment.Password,
            totp = SessionEnvironment.TotpAt(env.Clock.GetUtcNow()),
        })).StatusCode);
        return browser;
    }

    private async Task<(Browser Browser, Guid StaffId, Guid DeviceId)> SignedInAsync(string role, Guid site, string kind = "tablet")
    {
        var (browser, device) = await env.DeviceBrowserAsync(site, kind);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return (browser, staff, device);
    }

    private Task SetCareAreasAsync(Guid device, string areas) =>
        Sql.ExecuteAsync(env.Database.Superuser, $"update identity.device set care_areas = '{areas}' where id = '{device}'");

    private static Task<HttpResponseMessage> PostAsync(Browser browser, string path, object body) => browser.SendAsync(HttpMethod.Post, path, body, activity: true);

    private static async Task<JsonElement> GetAsync(Browser browser, string path)
    {
        var response = await browser.SendAsync(HttpMethod.Get, path, activity: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    /// <summary>A registered arrival of the site; triaged to <paramref name="zone"/> by a nurse when given.</summary>
    private async Task<Guid> ArrivalAsync(Guid site, string? zone, DateTimeOffset? triagedAt = null)
    {
        var (desk, _, _) = await SignedInAsync("DEO", site, "desk");
        var registered = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(), activity: true);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var arrival = (await Browser.JsonAsync(registered)).GetProperty("arrivalId").GetGuid();
        if (zone is not null)
        {
            var (nurse, _, _) = await SignedInAsync("Nurse", site);
            Assert.Equal(HttpStatusCode.Created, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(zone, triagedAt ?? env.Clock.Now))).StatusCode);
        }

        return arrival;
    }

    private static object Triage(string zone, DateTimeOffset at, string? remark = null) => new
    {
        performedAt = at,
        ruleVersionId = TriageTests.RuleV1,
        inputs = new { temperatureC = 37.0 },
        suggestedZone = "incomplete",
        firedRules = Array.Empty<string>(),
        confirmedZone = zone,
        overrideReason = "Looks unwell",
        remark,
    };

    private Task<string> ScalarAsync(string sql) => env.ScalarAsync(sql);

    private Task<string> StateAsync(Guid arrival) => ScalarAsync(
        $"select coalesce(responsible_doctor_id::text, '-') || '|' || (first_doctor_at is not null) || '|' || status from triage.arrival_state where arrival_id = '{arrival}'");

    // ---- care areas (ADR 0020 §2) --------------------------------------------------------------------------------

    [Fact]
    public async Task A_care_area_chosen_at_enrolment_comes_back_with_every_sign_in_so_the_filter_resets_to_it()
    {
        var admin = await CentralAdminAsync();
        var created = await admin.PostAsync("/api/v1/admin/enrolment-codes", new { siteId = Site1, kind = "tablet", label = "Red tablet 1", careAreas = new[] { "red" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var tablet = env.NewBrowser();
        Assert.Equal(HttpStatusCode.Created, (await tablet.PostAsync("/api/v1/devices/enrol", new { code = (await Browser.JsonAsync(created)).GetProperty("code").GetString() })).StatusCode);
        var nurse = await env.NewStaffAsync("Nurse", Site1);

        var signIn = await Browser.JsonAsync(await tablet.SignInAsync(SessionEnvironment.UserName(nurse)));

        Assert.Equal(["red"], signIn.GetProperty("careAreas").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal(["red"], (await GetAsync(tablet, "/api/v1/session")).GetProperty("careAreas").EnumerateArray().Select(a => a.GetString()));
    }

    [Fact]
    public async Task An_admin_changes_a_devices_care_area_audited_and_the_kinds_rules_are_kept()
    {
        var admin = await CentralAdminAsync();
        var (tablet, tabletId) = await env.DeviceBrowserAsync(Site1, "tablet");
        var (_, workstationId) = await env.DeviceBrowserAsync(Site1, "workstation");
        var (_, displayId) = await env.DeviceBrowserAsync(Site1, "display");
        Task<HttpResponseMessage> Put(Guid id, params string[] areas) => admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/devices/{id}/care-areas", new { careAreas = areas });

        Assert.Equal(HttpStatusCode.NoContent, (await Put(tabletId, "yellow")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Put(workstationId, "red", "yellow")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Put(workstationId, "all")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(tabletId, "red", "yellow")).StatusCode); // a tablet has one area
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(tabletId, "all")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(tabletId, "theatre")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(workstationId, "all", "red")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(displayId, "red")).StatusCode);

        Assert.Equal("yellow", await ScalarAsync($"select array_to_string(care_areas, ',') from identity.device where id = '{tabletId}'"));
        Assert.Equal("all", await ScalarAsync($"select array_to_string(care_areas, ',') from identity.device where id = '{workstationId}'"));
        Assert.Equal("1", await ScalarAsync($"select count(*) from audit.audit_log where action = 'device.care_areas_changed' and entity_id = '{tabletId}'"));
        var nurse = await env.NewStaffAsync("Nurse", Site1);
        Assert.Equal(["yellow"], (await Browser.JsonAsync(await tablet.SignInAsync(SessionEnvironment.UserName(nurse)))).GetProperty("careAreas").EnumerateArray().Select(a => a.GetString()));
    }

    [Fact]
    public async Task A_site_admin_cannot_change_another_sites_device_and_a_nurse_cannot_change_any()
    {
        var (_, device) = await env.DeviceBrowserAsync(Site1, "tablet");
        var (siteAdmin, _, _) = await SignedInAsync("Admin", Site2, "laptop");
        var (nurse, _, _) = await SignedInAsync("Nurse", Site1);

        Assert.Equal(HttpStatusCode.NotFound, (await siteAdmin.SendAsync(HttpMethod.Put, $"/api/v1/admin/devices/{device}/care-areas", new { careAreas = new[] { "red" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nurse.SendAsync(HttpMethod.Put, $"/api/v1/admin/devices/{device}/care-areas", new { careAreas = new[] { "red" } })).StatusCode);
        Assert.Equal("", await ScalarAsync($"select array_to_string(care_areas, ',') from identity.device where id = '{device}'"));
    }

    [Fact]
    public async Task A_device_with_no_care_area_set_shows_everything()
    {
        var (tablet, _, _) = await SignedInAsync("Nurse", Site1);

        Assert.Equal(["all"], (await GetAsync(tablet, "/api/v1/session")).GetProperty("careAreas").EnumerateArray().Select(a => a.GetString()));
    }

    // ---- cross-area attention (ADR 0020 §2, hazard H26) -----------------------------------------------------------

    private static async Task<List<JsonElement>> AttentionAsync(Browser browser, string query = "")
    {
        var body = await GetAsync(browser, $"/api/v1/board/attention{query}");
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(items.Count, body.GetProperty("count").GetInt32());
        return items;
    }

    [Fact]
    public async Task A_yellow_area_tablet_is_told_about_a_red_arrival_not_yet_seen_until_a_doctor_sees_it()
    {
        var red = await ArrivalAsync(Site1, "red");
        var (yellowNurse, _, device) = await SignedInAsync("Nurse", Site1);
        await SetCareAreasAsync(device, "{yellow}");
        // Sign in again so the session carries the new setting, as a real device does at the next shift.
        Assert.Equal(HttpStatusCode.Created, (await yellowNurse.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync("Nurse", Site1)))).StatusCode);

        var item = Assert.Single(await AttentionAsync(yellowNurse), i => i.GetProperty("arrivalId").GetGuid() == red);
        Assert.Equal("red", item.GetProperty("careArea").GetString());
        Assert.Contains("red_not_seen", item.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.False(item.TryGetProperty("displayName", out _)); // a banner, no names

        var (doctor, _, _) = await SignedInAsync("Doctor", Site1, "workstation");
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(doctor, $"/api/v1/arrivals/{red}/seen", new { })).StatusCode);

        Assert.DoesNotContain(await AttentionAsync(yellowNurse), i => i.GetProperty("arrivalId").GetGuid() == red);
    }

    [Fact]
    public async Task A_critical_retriage_in_another_area_counts_and_the_devices_own_area_and_untriaged_arrivals_do_not()
    {
        var green = await ArrivalAsync(Site1, "green", env.Clock.Now.AddMinutes(-80)); // Green re-triage due at 60 min: 20 min overdue = critical
        var red = await ArrivalAsync(Site1, "red");
        var untriaged = await ArrivalAsync(Site1, null);
        var otherSiteRed = await ArrivalAsync(Site2, "red");
        var (redTablet, _, device) = await SignedInAsync("Nurse", Site1);
        await SetCareAreasAsync(device, "{red}");
        Assert.Equal(HttpStatusCode.Created, (await redTablet.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync("Nurse", Site1)))).StatusCode);

        var items = await AttentionAsync(redTablet);

        var critical = Assert.Single(items, i => i.GetProperty("arrivalId").GetGuid() == green);
        Assert.Contains("retriage_critical", critical.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.DoesNotContain(items, i => i.GetProperty("arrivalId").GetGuid() == red); // its own area: already on its list
        Assert.DoesNotContain(items, i => i.GetProperty("arrivalId").GetGuid() == untriaged); // untriaged is in every filter (ADR 0018)
        Assert.DoesNotContain(items, i => i.GetProperty("arrivalId").GetGuid() == otherSiteRed);

        // The user tapped another filter: the count follows what is on screen, so the Red one is now "elsewhere".
        Assert.Contains(await AttentionAsync(redTablet, "?areas=green"), i => i.GetProperty("arrivalId").GetGuid() == red);
        Assert.Empty(await AttentionAsync(redTablet, "?areas=all"));
        Assert.Equal(HttpStatusCode.BadRequest, (await redTablet.SendAsync(HttpMethod.Get, "/api/v1/board/attention?areas=theatre", activity: true)).StatusCode);
    }

    [Fact]
    public async Task Board_cards_carry_their_care_area_and_responsible_doctor()
    {
        var red = await ArrivalAsync(Site1, "red");
        var (doctor, doctorId, _) = await SignedInAsync("Doctor", Site1, "workstation");
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(doctor, $"/api/v1/arrivals/{red}/seen", new { })).StatusCode);

        var card = (await GetAsync(doctor, "/api/v1/board")).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("arrivalId").GetGuid() == red);

        Assert.Equal("red", card.GetProperty("careArea").GetString());
        Assert.Equal(doctorId, card.GetProperty("responsibleDoctorId").GetGuid());
    }

    // ---- doctor seen, entered by the area nurse (ADR 0020 §3, hazards H27, H28) ----------------------------------

    [Fact]
    public async Task A_nurse_records_first_doctor_contact_for_a_named_doctor_on_shift_and_both_times_are_kept()
    {
        var arrival = await ArrivalAsync(Site1, "yellow");
        var (_, doctorId, _) = await SignedInAsync("Doctor", Site1, "workstation");
        var (nurse, nurseId, _) = await SignedInAsync("Nurse", Site1);
        var performedAt = env.Clock.Now.AddMinutes(-20);

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/seen", new { doctorId, performedAt, enteredAt = env.Clock.Now })).StatusCode);

        Assert.Equal($"{doctorId}|true|in_treatment", await StateAsync(arrival));
        Assert.Equal(performedAt.ToUnixTimeSeconds().ToString(), await ScalarAsync($"select extract(epoch from first_doctor_at)::bigint from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal($"{doctorId}|{nurseId}|true|20", await ScalarAsync(
            $"select doctor_id || '|' || entered_by || '|' || applied || '|' || extract(epoch from entered_at - performed_at)::int / 60 from triage.doctor_contact where arrival_id = '{arrival}'"));
        Assert.Equal("1", await ScalarAsync($"select count(*) from audit.audit_log where entity = 'triage.doctor_contact' and action = 'insert' and actor_id = '{nurseId}'"));

        var contact = Assert.Single((await GetAsync(nurse, $"/api/v1/arrivals/{arrival}/doctor-contacts")).GetProperty("items").EnumerateArray());
        Assert.Equal(doctorId, contact.GetProperty("doctorId").GetGuid());
        Assert.Equal(nurseId, contact.GetProperty("enteredBy").GetGuid());
        Assert.True(contact.GetProperty("applied").GetBoolean());
        Assert.Equal(doctorId, (await GetAsync(nurse, $"/api/v1/arrivals/{arrival}")).GetProperty("responsibleDoctorId").GetGuid());
    }

    public static TheoryData<string> Untrusted => ["future", "over_60_min", "off_shift", "other_site", "signed_out"];

    [Theory]
    [MemberData(nameof(Untrusted))]
    public async Task A_seen_that_cannot_be_trusted_is_kept_with_a_flag_and_the_arrival_stays_not_seen(string kind)
    {
        var arrival = await ArrivalAsync(Site1, "red");
        var (nurse, _, _) = await SignedInAsync("Nurse", Site1);
        var now = env.Clock.Now;
        Guid doctorId;
        if (kind is "off_shift")
        {
            doctorId = await env.NewStaffAsync("Doctor", Site1); // a doctor of the site who has not signed in this shift
        }
        else if (kind is "other_site")
        {
            (_, doctorId, _) = await SignedInAsync("Doctor", Site2, "workstation");
        }
        else
        {
            Browser doctor;
            (doctor, doctorId, _) = await SignedInAsync("Doctor", Site1, "workstation");
            if (kind is "signed_out")
            {
                Assert.Equal(HttpStatusCode.NoContent, (await doctor.SendAsync(HttpMethod.Delete, "/api/v1/session", activity: true)).StatusCode);
            }
        }

        var performedAt = kind switch { "future" => now.AddMinutes(10), "over_60_min" => now.AddMinutes(-61), _ => now.AddMinutes(-5) };
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/seen", new { doctorId, performedAt, enteredAt = now })).StatusCode);

        var expected = kind switch { "future" => "performed_at_in_future", "over_60_min" => "performed_over_60_min_before_entry", _ => "doctor_not_on_shift" };
        Assert.Equal("false|true", await ScalarAsync(
            $"select applied || '|' || ('{expected}' = any (validation_flags)) from triage.doctor_contact where arrival_id = '{arrival}'"));
        Assert.Equal("-|false|waiting", await StateAsync(arrival));
        Assert.Contains(await AttentionAsync(nurse, "?areas=green"), i => i.GetProperty("arrivalId").GetGuid() == arrival); // still "Red, not seen"
    }

    [Fact]
    public async Task A_nurse_must_name_the_doctor_and_the_desk_cannot_record_contact()
    {
        var arrival = await ArrivalAsync(Site1, "yellow");
        var (nurse, _, _) = await SignedInAsync("Nurse", Site1);
        var (desk, _, _) = await SignedInAsync("DEO", Site1, "desk");

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/seen", new { performedAt = env.Clock.Now })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(desk, $"/api/v1/arrivals/{arrival}/seen", new { })).StatusCode);
        Assert.Equal("0", await ScalarAsync($"select count(*) from triage.doctor_contact where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task The_pick_list_has_only_the_sites_doctors_on_shift_now()
    {
        var (nurse, _, _) = await SignedInAsync("Nurse", Site1);
        var (_, onShift, _) = await SignedInAsync("Doctor", Site1, "workstation");
        var offShift = await env.NewStaffAsync("Doctor", Site1);
        var (_, otherSite, _) = await SignedInAsync("Doctor", Site2, "workstation");
        var (signedOut, signedOutId, _) = await SignedInAsync("Doctor", Site1, "workstation");
        Assert.Equal(HttpStatusCode.NoContent, (await signedOut.SendAsync(HttpMethod.Delete, "/api/v1/session", activity: true)).StatusCode);

        var ids = (await GetAsync(nurse, "/api/v1/staff/doctors-on-shift")).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("staffId").GetGuid()).ToList();

        Assert.Contains(onShift, ids);
        Assert.DoesNotContain(offShift, ids);
        Assert.DoesNotContain(otherSite, ids);
        Assert.DoesNotContain(signedOutId, ids);
        var (desk, _, _) = await SignedInAsync("DEO", Site1, "desk");
        Assert.Equal(HttpStatusCode.Forbidden, (await desk.SendAsync(HttpMethod.Get, "/api/v1/staff/doctors-on-shift", activity: true)).StatusCode);
    }

    [Fact]
    public async Task A_correction_with_a_reason_is_a_new_row_the_original_is_kept_and_the_board_follows_it()
    {
        var arrival = await ArrivalAsync(Site1, "yellow");
        var (_, wrongDoctor, _) = await SignedInAsync("Doctor", Site1, "workstation");
        var (_, rightDoctor, _) = await SignedInAsync("Doctor", Site1, "workstation");
        var (nurse, _, _) = await SignedInAsync("Nurse", Site1);
        var now = env.Clock.Now;
        await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/seen", new { doctorId = wrongDoctor, performedAt = now.AddMinutes(-30), enteredAt = now });
        var original = Guid.Parse(await ScalarAsync($"select id from triage.doctor_contact where arrival_id = '{arrival}'"));

        var amended = await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/doctor-contacts/{original}/amendments",
            new { doctorId = rightDoctor, performedAt = now.AddMinutes(-10), reason = "Picked the wrong name", enteredAt = now });

        Assert.Equal(HttpStatusCode.Created, amended.StatusCode);
        var amendment = (await Browser.JsonAsync(amended)).GetProperty("contactId").GetGuid();
        Assert.Equal($"{wrongDoctor}|true", await ScalarAsync($"select doctor_id || '|' || applied from triage.doctor_contact where id = '{original}'"));
        Assert.Equal($"{original}|Picked the wrong name", await ScalarAsync($"select amends_id || '|' || amend_reason from triage.doctor_contact where id = '{amendment}'"));
        Assert.Equal($"{rightDoctor}|true|in_treatment", await StateAsync(arrival));
        Assert.Equal(now.AddMinutes(-10).ToUnixTimeSeconds().ToString(), await ScalarAsync($"select extract(epoch from first_doctor_at)::bigint from triage.arrival_state where arrival_id = '{arrival}'"));

        var items = (await GetAsync(nurse, $"/api/v1/arrivals/{arrival}/doctor-contacts")).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([original, amendment], items.Select(i => i.GetProperty("contactId").GetGuid()));
        Assert.Equal([amendment], items[0].GetProperty("amendedBy").EnumerateArray().Select(a => a.GetGuid()));
    }

    [Fact]
    public async Task A_nurses_correction_without_a_reason_is_kept_but_not_applied_a_doctors_is_applied()
    {
        var arrival = await ArrivalAsync(Site1, "yellow");
        var (doctor, doctorId, _) = await SignedInAsync("Doctor", Site1, "workstation");
        var (_, otherDoctor, _) = await SignedInAsync("Doctor", Site1, "workstation");
        var (nurse, _, _) = await SignedInAsync("Nurse", Site1);
        await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/seen", new { doctorId, performedAt = env.Clock.Now.AddMinutes(-5) });
        var original = Guid.Parse(await ScalarAsync($"select id from triage.doctor_contact where arrival_id = '{arrival}'"));

        var byNurse = await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/doctor-contacts/{original}/amendments", new { doctorId = otherDoctor });
        Assert.Equal(HttpStatusCode.Created, byNurse.StatusCode);
        var nurseRow = (await Browser.JsonAsync(byNurse)).GetProperty("contactId").GetGuid();
        Assert.Equal("false|true", await ScalarAsync($"select applied || '|' || ('amend_reason_missing' = any (validation_flags)) from triage.doctor_contact where id = '{nurseRow}'"));
        Assert.StartsWith($"{doctorId}|", await StateAsync(arrival));

        var byDoctor = await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/doctor-contacts/{original}/amendments", new { performedAt = env.Clock.Now.AddMinutes(-3) });
        Assert.Equal(HttpStatusCode.Created, byDoctor.StatusCode);
        Assert.StartsWith($"{doctorId}|true", await StateAsync(arrival));
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/doctor-contacts/{Guid.CreateVersion7()}/amendments", new { reason = "x" })).StatusCode);
    }

    [Fact]
    public async Task Doctor_contact_rows_are_append_only_for_the_runtime_roles()
    {
        var arrival = await ArrivalAsync(Site1, "yellow");
        var (doctor, _, _) = await SignedInAsync("Doctor", Site1, "workstation");
        await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/seen", new { });

        foreach (var role in new[] { env.Database.App, env.Database.System })
        {
            foreach (var sql in new[] { $"update triage.doctor_contact set applied = false where arrival_id = '{arrival}'", $"delete from triage.doctor_contact where arrival_id = '{arrival}'" })
            {
                var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ScalarAsync<object>(role, sql, Sql.SiteScope(Site1)));
                Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
            }
        }
    }

    [Fact]
    public async Task A_second_seen_does_not_replace_the_responsible_doctor()
    {
        var arrival = await ArrivalAsync(Site1, "yellow");
        var (first, firstId, _) = await SignedInAsync("Doctor", Site1, "workstation");
        var (second, _, _) = await SignedInAsync("Doctor", Site1, "workstation");

        await PostAsync(first, $"/api/v1/arrivals/{arrival}/seen", new { });
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(second, $"/api/v1/arrivals/{arrival}/seen", new { })).StatusCode);

        Assert.StartsWith($"{firstId}|true", await StateAsync(arrival));
        Assert.Equal("1", await ScalarAsync($"select count(*) from triage.doctor_contact where arrival_id = '{arrival}' and applied"));
    }

    [Fact]
    public async Task An_assessment_with_no_seen_makes_its_author_the_responsible_doctor()
    {
        var arrival = await ArrivalAsync(Site1, "yellow");
        var (doctor, doctorId, _) = await SignedInAsync("Doctor", Site1, "workstation");

        Assert.Equal(HttpStatusCode.Created, (await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now, kind = "medical", findings = new { rs = new { nad = true } } })).StatusCode);

        Assert.StartsWith($"{doctorId}|true", await StateAsync(arrival));
    }

    // ---- re-triage remark (ADR 0020 §5) ---------------------------------------------------------------------------

    [Fact]
    public async Task A_retriage_remark_is_kept_in_the_timeline_drives_no_rule_and_stays_out_of_the_audit_log()
    {
        var arrival = await ArrivalAsync(Site1, "yellow");
        var (nurse, _, _) = await SignedInAsync("Nurse", Site1);
        var tooLong = new string('x', 281);

        Assert.Equal(HttpStatusCode.Created, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage("yellow", env.Clock.Now, "Pain easing after analgesia"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage("yellow", env.Clock.Now, tooLong))).StatusCode);

        var triages = (await GetAsync(nurse, $"/api/v1/arrivals/{arrival}")).GetProperty("triages").EnumerateArray().ToList();
        Assert.Contains(triages, t => t.GetProperty("remark").GetString() == "Pain easing after analgesia");
        var longOne = triages.Single(t => t.GetProperty("remark").GetString() == tooLong); // kept whole, flagged (never rejected for content)
        Assert.Contains("remark_too_long", longOne.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("0", await ScalarAsync($"select count(*) from triage.triage where arrival_id = '{arrival}' and inputs ? 'remark'"));
        Assert.Equal("0", await ScalarAsync($"select count(*) from audit.audit_log where entity = 'triage.triage' and after::text like '%Pain easing%'"));
    }
}
