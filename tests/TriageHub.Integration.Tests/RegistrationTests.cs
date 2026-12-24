using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Step 1.5: registering an arrival (ADR 0015 B4, B9; ADR 0017 §2). A retried create makes no second patient or arrival,
/// the token is the server's daily number or the device's offline token, an unknown patient always has an age and a sex,
/// and a blank phone or address needs a reason. Names, phones and UHIDs below are synthetic.
/// </summary>
public sealed partial class RegistrationTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static async Task<(Browser Browser, Guid Staff)> DeskAsync(SessionEnvironment env, Guid? site = null, string role = "DEO", ApiFactory? api = null)
    {
        var (browser, _) = await env.DeviceBrowserAsync(site ?? SessionEnvironment.Site1, "desk", api);
        var staff = await env.NewStaffAsync(role, site ?? SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return (browser, staff);
    }

    internal static object Known(string? name = null, string? phone = "00000 91234", string? address = "Synthetic Lane, Thiruvananthapuram", string? uhid = null, int age = 42) => new
    {
        name = name ?? $"Test{Guid.NewGuid():N}"[..12],
        sex = "female",
        ageEstimateYears = age,
        phone,
        address,
        uhid,
    };

    internal static object Register(Guid? arrivalId = null, object? newPatient = null, Guid? patientId = null, object? more = null)
    {
        var fields = new Dictionary<string, object?>
        {
            ["arrivalId"] = arrivalId ?? Guid.CreateVersion7(),
            ["modeOfArrival"] = "walk_in",
            ["patientId"] = patientId,
            ["newPatient"] = newPatient ?? (patientId is null ? Known() : null),
        };
        foreach (var property in more?.GetType().GetProperties() ?? [])
        {
            fields[property.Name] = property.GetValue(more);
        }

        return fields;
    }

    private static Task<HttpResponseMessage> PostAsync(Browser browser, string path, object body, Guid? key = null) =>
        browser.SendAsync(HttpMethod.Post, path, body, activity: true, tweak: r =>
        {
            if (key is not null)
            {
                r.Headers.Remove("Idempotency-Key");
                r.Headers.Add("Idempotency-Key", key.ToString());
            }
        });

    private Task<long> CountAsync(string table, string where) => Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from {table} where {where}");

    [Fact]
    public async Task A_new_patient_is_registered_with_an_arrival_and_the_next_daily_token()
    {
        var (desk, staff) = await DeskAsync(env);
        var arrivalId = Guid.CreateVersion7();

        var first = await PostAsync(desk, "/api/v1/arrivals", Register(arrivalId));
        var second = await PostAsync(desk, "/api/v1/arrivals", Register());

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var one = await Browser.JsonAsync(first);
        var two = await Browser.JsonAsync(second);
        Assert.Equal(arrivalId, one.GetProperty("arrivalId").GetGuid());
        Assert.Matches(@"^\d{3}$", one.GetProperty("token").GetString()!);
        Assert.Equal(int.Parse(one.GetProperty("token").GetString()!) + 1, int.Parse(two.GetProperty("token").GetString()!));
        Assert.Equal("waiting", one.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, one.GetProperty("currentZone").ValueKind);
        Assert.Equal(staff.ToString(), await env.ScalarAsync($"select created_by from registration.arrival where id = '{arrivalId}'"));
        Assert.Equal(1, await CountAsync("platform.outbox", $"type = 'ArrivalRegistered' and entity_id = '{arrivalId}'"));
    }

    [Fact]
    public async Task A_retried_create_makes_no_second_patient_or_arrival()
    {
        var (desk, _) = await DeskAsync(env);
        var arrivalId = Guid.CreateVersion7();
        var patientId = Guid.CreateVersion7();
        var body = Register(arrivalId, Known(), patientId);
        var key = Guid.CreateVersion7();

        var first = await PostAsync(desk, "/api/v1/arrivals", body, key);
        var sameKey = await PostAsync(desk, "/api/v1/arrivals", body, key);
        var newKey = await PostAsync(desk, "/api/v1/arrivals", body, Guid.CreateVersion7());

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, sameKey.StatusCode);
        Assert.True(sameKey.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(HttpStatusCode.OK, newKey.StatusCode);
        Assert.Equal((await Browser.JsonAsync(first)).GetProperty("token").GetString(), (await Browser.JsonAsync(newKey)).GetProperty("token").GetString());
        Assert.Equal(1, await CountAsync("registration.arrival", $"id = '{arrivalId}'"));
        Assert.Equal(1, await CountAsync("registration.patient", $"id = '{patientId}'"));
    }

    [Fact]
    public async Task A_retry_does_not_use_up_a_token()
    {
        var (desk, _) = await DeskAsync(env);
        var body = Register();
        var created = await Browser.JsonAsync(await PostAsync(desk, "/api/v1/arrivals", body));
        await PostAsync(desk, "/api/v1/arrivals", body);
        var next = await Browser.JsonAsync(await PostAsync(desk, "/api/v1/arrivals", Register()));

        Assert.Equal(int.Parse(created.GetProperty("token").GetString()!) + 1, int.Parse(next.GetProperty("token").GetString()!));
    }

    [Fact]
    public async Task An_arrival_id_used_at_another_site_is_a_conflict_not_a_leak()
    {
        var (site1, _) = await DeskAsync(env);
        var (site2, _) = await DeskAsync(env, SessionEnvironment.Site2);
        var arrivalId = Guid.CreateVersion7();
        await PostAsync(site1, "/api/v1/arrivals", Register(arrivalId));

        var response = await PostAsync(site2, "/api/v1/arrivals", Register(arrivalId));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("id_in_use", await Browser.CodeAsync(response));
    }

    [Fact]
    public async Task An_offline_token_is_kept_as_is_and_may_not_be_used_twice()
    {
        var (desk, _) = await DeskAsync(env);
        var token = $"T2-{Random.Shared.Next(10, 99)}";

        var first = await PostAsync(desk, "/api/v1/arrivals", Register(more: new { token }));
        var again = await PostAsync(desk, "/api/v1/arrivals", Register(more: new { token }));
        var bad = await PostAsync(desk, "/api/v1/arrivals", Register(more: new { token = "not a token!" }));

        Assert.Equal(token, (await Browser.JsonAsync(first)).GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("token_in_use", await Browser.CodeAsync(again));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task An_unknown_patient_has_an_estimated_age_and_sex_and_a_label()
    {
        var (desk, _) = await DeskAsync(env);
        var arrivalId = Guid.CreateVersion7();
        var unknown = new { sex = "male", ageEstimateYears = 40, identifyingMarks = "Scar on left forearm" };

        var response = await PostAsync(desk, "/api/v1/arrivals", Register(arrivalId, unknown, more: new { isUnknown = true, phoneSkipReason = "unconscious", addressSkipReason = "unconscious" }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var row = await env.ScalarAsync($"select p.is_unknown || '/' || p.sex || '/' || p.age_estimate_years || '/' || coalesce(p.name, '-') from registration.arrival a join registration.patient p on p.id = a.patient_id where a.id = '{arrivalId}'");
        Assert.Equal("true/male/40/-", row);
        Assert.Equal("Unknown male ~40", (await Browser.JsonAsync(response)).GetProperty("patientLabel").GetString());
    }

    [Theory]
    [InlineData("unknown, no age")]
    [InlineData("unknown, no sex")]
    [InlineData("known, no age")]
    [InlineData("known, no name")]
    [InlineData("known, birth date in the future")]
    [InlineData("known, age 400")]
    public async Task Age_and_sex_are_always_present_and_a_known_patient_has_a_name(string case_)
    {
        var (desk, _) = await DeskAsync(env);
        var (patient, unknown) = case_ switch
        {
            "unknown, no age" => ((object)new { sex = "male" }, true),
            "unknown, no sex" => (new { ageEstimateYears = 30 }, true),
            "known, no age" => (new { name = "Test Nameless", sex = "male", phone = "00000 11111", address = "x" }, false),
            "known, no name" => (new { sex = "male", ageEstimateYears = 30, phone = "00000 11111", address = "x" }, false),
            "known, birth date in the future" => (new { name = "Test Future", sex = "male", birthDate = "2999-01-01", phone = "00000 11111", address = "x" }, false),
            _ => (new { name = "Test Old", sex = "male", ageEstimateYears = 400, phone = "00000 11111", address = "x" }, false),
        };

        var response = await PostAsync(desk, "/api/v1/arrivals", Register(newPatient: patient, more: new { isUnknown = unknown, phoneSkipReason = "unconscious", addressSkipReason = "unconscious" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_blank_phone_or_address_needs_a_reason_and_a_missing_uhid_never_blocks()
    {
        var (desk, _) = await DeskAsync(env);
        var noPhone = Known(phone: null);
        var noAddress = Known(address: " ");

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(desk, "/api/v1/arrivals", Register(newPatient: noPhone, more: new { phoneSkipReason = (string?)null }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(desk, "/api/v1/arrivals", Register(newPatient: noAddress))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(desk, "/api/v1/arrivals", Register(newPatient: noPhone, more: new { phoneSkipReason = "whatever" }))).StatusCode);

        var id = Guid.CreateVersion7();
        var ok = await PostAsync(desk, "/api/v1/arrivals", Register(id, Known(phone: null, address: null, uhid: null), more: new { phoneSkipReason = "no_phone", addressSkipReason = "not_known" }));
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal("no_phone/not_known/", await env.ScalarAsync(
            $"select a.phone_skip_reason || '/' || a.address_skip_reason || '/' || coalesce(p.uhid, '') from registration.arrival a join registration.patient p on p.id = a.patient_id where a.id = '{id}'"));
    }

    [Fact]
    public async Task A_skip_reason_given_with_a_phone_is_not_stored()
    {
        var (desk, _) = await DeskAsync(env);
        var id = Guid.CreateVersion7();

        await PostAsync(desk, "/api/v1/arrivals", Register(id, Known(), more: new { phoneSkipReason = "refused" }));

        Assert.Equal("", await env.ScalarAsync($"select coalesce(phone_skip_reason, '') from registration.arrival where id = '{id}'"));
    }

    [Fact]
    public async Task An_offline_registration_missing_a_skip_reason_is_kept_with_a_flag()
    {
        var (desk, _) = await DeskAsync(env);
        var id = Guid.CreateVersion7();

        var response = await PostAsync(desk, "/api/v1/arrivals", Register(id, Known(phone: null), more: new { token = $"T3-{Random.Shared.Next(10, 99)}" }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("phone_skip_reason_missing", await env.ScalarAsync($"select array_to_string(validation_flags, ',') from registration.arrival where id = '{id}'"));
    }

    [Fact]
    public async Task Brought_dead_awaits_a_doctor_and_has_no_zone()
    {
        var (desk, _) = await DeskAsync(env);

        var response = await PostAsync(desk, "/api/v1/arrivals", Register(more: new { broughtDeadAwaitingDoctor = true }));

        var body = await Browser.JsonAsync(response);
        Assert.Equal("awaiting_death_confirmation", body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("currentZone").ValueKind);
    }

    [Fact]
    public async Task Possible_mlc_travels_in_the_arrival_event()
    {
        var (desk, _) = await DeskAsync(env);
        var id = Guid.CreateVersion7();

        await PostAsync(desk, "/api/v1/arrivals", Register(id, more: new { possibleMlc = true }));

        Assert.Equal("true", await env.ScalarAsync($"select payload->>'possibleMlc' from platform.outbox where entity_id = '{id}'"));
    }

    [Theory]
    [InlineData("HospitalManager", false)]
    [InlineData("Doctor", false)]
    [InlineData("Nurse", true)]
    [InlineData("DEO", true)]
    public async Task Only_the_deo_and_the_nurse_register_arrivals(string role, bool allowed)
    {
        var (browser, _) = await DeskAsync(env, role: role);

        var response = await PostAsync(browser, "/api/v1/arrivals", Register());

        Assert.Equal(allowed ? HttpStatusCode.Created : HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_nurse_is_not_a_central_role_and_a_central_role_cannot_register()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync("Coordinator", null, SessionEnvironment.TotpSecret);
        await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(env.Clock.GetUtcNow()));

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(browser, "/api/v1/arrivals", Register())).StatusCode);
    }

    [Fact]
    public async Task Registering_an_existing_patient_of_this_site_adds_an_arrival_and_no_patient()
    {
        var (desk, _) = await DeskAsync(env);
        var patientId = Guid.CreateVersion7();
        await PostAsync(desk, "/api/v1/arrivals", Register(newPatient: Known(), patientId: patientId));

        var again = await PostAsync(desk, "/api/v1/arrivals", Register(patientId: patientId));

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(2, await CountAsync("registration.arrival", $"patient_id = '{patientId}'"));
        Assert.Equal(1, await CountAsync("registration.patient", $"id = '{patientId}'"));
    }

    [Fact]
    public async Task A_patient_of_another_site_cannot_be_attached_by_id_alone()
    {
        var (site1, _) = await DeskAsync(env);
        var (site2, _) = await DeskAsync(env, SessionEnvironment.Site2);
        var uhid = $"SYN-X-{Random.Shared.Next(100000, 999999)}";
        var patientId = Guid.CreateVersion7();
        await PostAsync(site2, "/api/v1/arrivals", Register(newPatient: Known(uhid: uhid), patientId: patientId));

        var guess = await PostAsync(site1, "/api/v1/arrivals", Register(patientId: patientId));
        var wrongKey = await PostAsync(site1, "/api/v1/arrivals", Register(patientId: patientId, more: new { exactLookup = new { uhid = "SYN-X-000000" } }));
        var proven = await PostAsync(site1, "/api/v1/arrivals", Register(patientId: patientId, more: new { exactLookup = new { uhid } }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, guess.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongKey.StatusCode);
        Assert.Equal(HttpStatusCode.Created, proven.StatusCode);
        Assert.Equal(1, await CountAsync("registration.patient", $"id = '{patientId}'"));
    }

    [Fact]
    public async Task A_uhid_that_already_belongs_to_a_patient_links_to_that_patient_and_is_flagged_not_rejected()
    {
        var (desk, _) = await DeskAsync(env);
        var uhid = $"SYN-C-{Random.Shared.Next(100000, 999999)}";
        var patientId = Guid.CreateVersion7();
        await PostAsync(desk, "/api/v1/arrivals", Register(newPatient: Known(uhid: uhid), patientId: patientId));
        var arrivalId = Guid.CreateVersion7();

        var response = await PostAsync(desk, "/api/v1/arrivals", Register(arrivalId, Known(uhid: uhid)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(patientId.ToString(), await env.ScalarAsync($"select patient_id from registration.arrival where id = '{arrivalId}'"));
        Assert.Equal("uhid_clash", await env.ScalarAsync($"select array_to_string(validation_flags, ',') from registration.arrival where id = '{arrivalId}'"));
        Assert.Equal(1, await CountAsync("registration.patient", $"uhid = '{uhid}'"));
    }

    [Fact]
    public async Task Exact_lookups_on_the_register_paths_are_audited_without_the_key()
    {
        var (site1, staff) = await DeskAsync(env);
        var (site2, _) = await DeskAsync(env, SessionEnvironment.Site2);
        var uhid = $"SYN-A-{Random.Shared.Next(100000, 999999)}";
        var patientId = Guid.CreateVersion7();
        await PostAsync(site2, "/api/v1/arrivals", Register(newPatient: Known(uhid: uhid), patientId: patientId));
        var rows = $"select count(*) from audit.audit_log where action = 'patient.exact_lookup' and actor_id = '{staff}' and entity_id = '{patientId}'";

        await PostAsync(site1, "/api/v1/arrivals", Register(newPatient: Known(uhid: uhid)));
        Assert.Equal("1", await env.ScalarAsync(rows));
        var uhid2 = $"SYN-A-{Random.Shared.Next(100000, 999999)}";
        var other = Guid.CreateVersion7();
        await PostAsync(site2, "/api/v1/arrivals", Register(newPatient: Known(uhid: uhid2), patientId: other));
        await PostAsync(site1, "/api/v1/arrivals", Register(patientId: other, more: new { exactLookup = new { uhid = uhid2 } }));
        Assert.Equal("1", await env.ScalarAsync(rows.Replace(patientId.ToString(), other.ToString())));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from audit.audit_log where action like 'patient.%' and after::text ilike '%{uhid}%' or after::text ilike '%{uhid2}%'"));
    }

    [Fact]
    public async Task Another_sites_unknown_patient_cannot_be_attached_even_with_its_exact_phone()
    {
        var (site1, _) = await DeskAsync(env);
        var (site2, _) = await DeskAsync(env, SessionEnvironment.Site2);
        var phone = $"0{Random.Shared.NextInt64(100_000_000, 999_999_999)}";
        var patientId = Guid.CreateVersion7();
        await PostAsync(site2, "/api/v1/arrivals", Register(newPatient: new { sex = "male", ageEstimateYears = 40, phone, identifyingMarks = "Tattoo" }, patientId: patientId,
            more: new { isUnknown = true, addressSkipReason = "unconscious" }));

        var response = await PostAsync(site1, "/api/v1/arrivals", Register(patientId: patientId, more: new { exactLookup = new { phone } }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task An_age_estimate_out_of_range_is_refused_even_with_a_valid_birth_date()
    {
        var (desk, _) = await DeskAsync(env);
        var patient = new { name = "Test Both", sex = "male", birthDate = "1990-01-01", ageEstimateYears = 500, phone = "00000 11111", address = "x" };

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(desk, "/api/v1/arrivals", Register(newPatient: patient))).StatusCode);
    }

    [Fact]
    public async Task Search_text_is_not_left_on_the_trace()
    {
        // The listener sees every test's requests, on other threads, so the list must be thread-safe.
        var tags = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal),
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                foreach (var t in activity.TagObjects)
                {
                    tags.Enqueue($"{t.Key}={t.Value}");
                }
            },
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        var (desk, _) = await DeskAsync(env);

        await desk.GetAsync("/api/v1/board?q=Zztracecheck");

        Assert.DoesNotContain(tags, t => t.Contains("Zztracecheck", StringComparison.Ordinal));
        Assert.Contains("url.query=[redacted]", tags);
    }

    [Fact]
    public async Task Nothing_identifying_reaches_a_log_or_an_audit_value()
    {
        var logs = new LogCapture();
        using var api = env.Create(logs: logs);
        var (desk, _) = await DeskAsync(env, api: api);
        var name = $"Zzlogtest{Guid.NewGuid():N}"[..16];
        var uhid = $"SYN-L-{Random.Shared.Next(100000, 999999)}";

        await PostAsync(desk, "/api/v1/arrivals", Register(newPatient: Known(name, "00000 77123", "Synthetic Lane 77", uhid)));
        await desk.PostAsync("/api/v1/patients/search", new { q = name });
        await desk.PostAsync("/api/v1/patients/search", new { q = uhid });

        foreach (var secret in new[] { name, "77123", "Synthetic Lane 77", uhid })
        {
            Assert.DoesNotContain(logs.Lines, line => line.Contains(secret, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(0, await CountAsync("audit.audit_log", $"before::text ilike '%{secret}%' or after::text ilike '%{secret}%'"));
        }
    }

    [Fact]
    public async Task The_slip_is_an_80_mm_page_with_the_token_and_no_patient_details()
    {
        var (desk, _) = await DeskAsync(env);
        var name = $"Zzslip{Guid.NewGuid():N}"[..12];
        var id = Guid.CreateVersion7();
        var created = await Browser.JsonAsync(await PostAsync(desk, "/api/v1/arrivals", Register(id, Known(name))));

        var response = await desk.GetAsync($"/api/v1/arrivals/{id}/slip");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/html", response.Content.Headers.ContentType!.ToString());
        var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Matches(PageSize80Mm(), html);
        Assert.Contains(created.GetProperty("token").GetString()!, html);
        Assert.DoesNotContain(name, html);
        // Phase 1 prints synthetic data only: every slip says so (ADR 0019 §8).
        Assert.Contains(">Synthetic<", html);
        Assert.Equal(HttpStatusCode.NotFound, (await desk.GetAsync($"/api/v1/arrivals/{Guid.CreateVersion7()}/slip")).StatusCode);
    }

    /// <summary>
    /// The page Playwright prints to PDF at 80 mm (<c>tests/slip</c>) is exactly what the API serves: this fails if the slip
    /// changes without the fixture. Regenerate with <c>UPDATE_SLIP_FIXTURE=1 dotnet test</c>.
    /// </summary>
    [Fact]
    public async Task The_slip_served_is_the_fixture_the_pdf_test_prints()
    {
        var (desk, _) = await DeskAsync(env);
        var id = Guid.CreateVersion7();
        await PostAsync(desk, "/api/v1/arrivals", Register(id, more: new { token = "T9-07", arrivedAt = "2026-01-15T04:30:00Z" }));

        var html = await (await desk.GetAsync($"/api/v1/arrivals/{id}/slip")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        var path = Repository.Path("tests", "slip", "fixtures", "slip.html");
        if (Environment.GetEnvironmentVariable("UPDATE_SLIP_FIXTURE") == "1")
        {
            await File.WriteAllTextAsync(path, html, TestContext.Current.CancellationToken);
        }

        Assert.Equal((await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n"), html.ReplaceLineEndings("\n"));
    }

    [GeneratedRegex(@"@page\s*\{[^}]*size:\s*80mm")]
    private static partial Regex PageSize80Mm();
}
