using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Integration.Tests;

/// <summary>Shift sign-in, resume, lock and the 15-minute idle rule (ADR 0009, ADR 0015 B5, S1, S2; N18).</summary>
public sealed class SessionTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly Guid SeededNurse = Guid.Parse("01930000-0001-7000-8000-000000000012");

    private async Task<(Browser Browser, Guid DeviceId, Guid Staff)> SignedInAsync(string role = "Nurse", string kind = "tablet", string? totp = null)
    {
        var (browser, deviceId) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, kind);
        var staff = await env.NewStaffAsync(role, role is "Coordinator" or "Admin" ? null : SessionEnvironment.Site1, totp);
        var response = await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: totp is null ? null : SessionEnvironment.TotpAt(env.Clock.GetUtcNow()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (browser, deviceId, staff);
    }

    [Fact]
    public async Task Sign_in_returns_the_session_and_sets_hardened_cookies()
    {
        var (browser, _, staff) = await SignedInAsync();

        var body = (await Browser.JsonAsync(await browser.GetAsync("/api/v1/session")));
        Assert.Equal(staff, body.GetProperty("staffId").GetGuid());
        Assert.Equal("Nurse", body.GetProperty("roles")[0].GetString());
        Assert.Equal("tablet", body.GetProperty("deviceKind").GetString());
        Assert.Equal(120, body.GetProperty("idleHideSeconds").GetInt32());
        Assert.Equal(env.Clock.GetUtcNow().AddHours(12), body.GetProperty("shiftExpiresAt").GetDateTimeOffset());
        var cookie = browser.RawSetCookies[Browser.SessionCookie].ToLowerInvariant();
        Assert.Contains("httponly", cookie);
        Assert.Contains("secure", cookie);
        Assert.Contains("samesite=strict", cookie);
        Assert.Contains("path=/", cookie);
        Assert.DoesNotContain("domain=", cookie);
    }

    [Fact]
    public async Task Sign_in_needs_a_registered_device()
    {
        var anonymous = env.NewBrowser();
        var unknown = env.NewBrowser();
        unknown.SetCookie(Browser.DeviceCookie, "not-a-credential");

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SignInAsync("s01.nurse")).StatusCode);
        var response = await unknown.SignInAsync("s01.nurse");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("device_required", await Browser.CodeAsync(response));
        Assert.Null(unknown.Cookie(Browser.SessionCookie));
    }

    [Fact]
    public async Task A_display_cannot_sign_staff_in()
    {
        var (display, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "display");

        Assert.Equal(HttpStatusCode.Forbidden, (await display.SignInAsync("s01.nurse")).StatusCode);
    }

    [Fact]
    public async Task A_wrong_password_and_an_unknown_user_look_the_same()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);

        var wrong = await browser.SignInAsync("s01.nurse", password: "wrong-password");
        var unknown = await browser.SignInAsync("nobody.here");

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(await Browser.CodeAsync(wrong), await Browser.CodeAsync(unknown));
        Assert.Null(browser.Cookie(Browser.SessionCookie));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("123")]
    [InlineData("12345")]
    [InlineData("abcd")]
    public async Task Site_staff_must_set_a_four_digit_pin(string? pin)
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);

        var response = await browser.SignInAsync("s01.nurse", pin: pin!);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_session_carries_the_sites_temperature_unit_F_unless_the_site_chose_C()
    {
        var (browser, _, _) = await SignedInAsync();
        Assert.Equal("F", (await Browser.JsonAsync(await browser.GetAsync("/api/v1/session"))).GetProperty("temperatureUnit").GetString());

        // Site 2 is set to °C in the test configuration (ADR 0019 §9: a per-site value until S18).
        var (other, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site2);
        var staff = await env.NewStaffAsync("Nurse", SessionEnvironment.Site2);
        var response = await other.SignInAsync(SessionEnvironment.UserName(staff));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("C", (await Browser.JsonAsync(response)).GetProperty("temperatureUnit").GetString());
    }

    [Fact]
    public async Task Site_staff_cannot_sign_in_on_another_sites_device()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site2);

        var response = await browser.SignInAsync("s01.nurse");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Staff_whose_role_has_ended_cannot_sign_in()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);
        var staff = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.staff_role set valid_to = '2026-01-02+05:30' where staff_id = '{staff}'");

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
    }

    [Fact]
    public async Task Central_roles_need_a_valid_totp_code_and_no_pin()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync("Coordinator", null, SessionEnvironment.TotpSecret);
        var userName = SessionEnvironment.UserName(staff);
        var now = env.Clock.GetUtcNow();

        var none = await browser.PostAsync("/api/v1/session", new { userName, password = SessionEnvironment.Password });
        var wrong = await browser.PostAsync("/api/v1/session", new { userName, password = SessionEnvironment.Password, totp = "000000" });
        var stale = await browser.PostAsync("/api/v1/session", new { userName, password = SessionEnvironment.Password, totp = SessionEnvironment.TotpAt(now.AddMinutes(-5)) });
        var good = await browser.PostAsync("/api/v1/session", new { userName, password = SessionEnvironment.Password, totp = SessionEnvironment.TotpAt(now) });

        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        Assert.Equal(HttpStatusCode.Created, good.StatusCode);
        Assert.Equal(300, (await Browser.JsonAsync(await browser.GetAsync("/api/v1/session"))).GetProperty("idleHideSeconds").GetInt32());
    }

    [Fact]
    public async Task A_one_time_code_signs_in_once_even_when_two_requests_come_at_the_same_moment()
    {
        var staff = await env.NewStaffAsync("Coordinator", null, SessionEnvironment.TotpSecret);
        var now = env.Clock.GetUtcNow();
        async Task<HttpStatusCode> SignIn(DateTimeOffset at)
        {
            var (laptop, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
            return (await laptop.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(at))).StatusCode;
        }

        var together = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SignIn(now)));

        Assert.Single(together, HttpStatusCode.Created);
        Assert.Equal(4, together.Count(s => s == HttpStatusCode.Unauthorized));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignIn(now.AddSeconds(-30))); // the code before it, still in its window
        Assert.Equal(HttpStatusCode.Created, await SignIn(now.AddSeconds(30)));
        Assert.Equal("5", await env.ScalarAsync("select count(*) from audit.audit_log where action = 'session.sign_in_failed' and after::text like '%totp_used%'"));
    }

    [Fact]
    public async Task A_wrong_password_does_not_spend_the_code()
    {
        var staff = await env.NewStaffAsync("Coordinator", null, SessionEnvironment.TotpSecret);
        var (laptop, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var code = SessionEnvironment.TotpAt(env.Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.Unauthorized, (await laptop.SignInAsync(SessionEnvironment.UserName(staff), password: "not-it", totp: code)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await laptop.SignInAsync(SessionEnvironment.UserName(staff), totp: code)).StatusCode);
    }

    [Fact]
    public async Task An_older_password_hash_still_signs_in_and_is_stored_again_with_the_rounds_of_the_asvs_table()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);
        var staff = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        var old = new Microsoft.AspNetCore.Identity.PasswordHasher<string>().HashPassword("staff", SessionEnvironment.Password); // the framework's 100,000
        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.staff set password_hash = '{old}' where id = '{staff}'");
        Assert.Equal(100_000u, Rounds(old));

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.SignInAsync(SessionEnvironment.UserName(staff), password: "not-it")).StatusCode);
        Assert.Equal(old, await env.ScalarAsync($"select password_hash from identity.staff where id = '{staff}'"));
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);

        var stored = await env.ScalarAsync($"select password_hash from identity.staff where id = '{staff}'");
        Assert.Equal(210_000u, Rounds(stored));
        Assert.Equal(210_000u, Rounds(await env.ScalarAsync($"select pin_hash from identity.device_session where staff_id = '{staff}'")));
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        Assert.Equal(stored, await env.ScalarAsync($"select password_hash from identity.staff where id = '{staff}'"));
    }

    /// <summary>The rounds are bytes 5 to 8 of the framework's hash format, after the version and the kind of HMAC.</summary>
    private static uint Rounds(string hash) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(Convert.FromBase64String(hash).AsSpan(5));

    [Fact]
    public async Task No_answer_of_the_server_may_be_kept_by_a_browser()
    {
        var (browser, _, _) = await SignedInAsync();
        foreach (var path in new[] { "/api/v1/session", "/api/v1/board", "/api/v1/rules/active", "/api/v1/nothing-here", "/health/live" })
        {
            var answer = await browser.GetAsync(path);
            Assert.True(answer.Headers.CacheControl?.NoStore, $"{path}: {(int)answer.StatusCode}");
        }

        Assert.True((await env.NewBrowser().GetAsync("/api/v1/board")).Headers.CacheControl?.NoStore); // refused, not signed in
    }

    [Fact]
    public async Task A_central_role_without_an_enrolled_totp_cannot_sign_in()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync("Analyst", null);

        var response = await browser.PostAsync("/api/v1/session", new { userName = SessionEnvironment.UserName(staff), password = SessionEnvironment.Password });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Site_staff_are_not_asked_for_a_totp_code()
    {
        await SignedInAsync("Doctor");
    }

    [Fact]
    public async Task Without_a_session_the_session_endpoint_says_so_and_sets_the_xsrf_cookie()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);

        var response = await browser.GetAsync("/api/v1/session");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var refusal = await Browser.JsonAsync(response);
        Assert.Equal("session_required", refusal.GetProperty("code").GetString());
        Assert.Equal("tablet", refusal.GetProperty("deviceKind").GetString()); // so the app asks nothing a tablet may not read
        Assert.NotNull(browser.Cookie(Browser.XsrfCookie));
        Assert.DoesNotContain("httponly", browser.RawSetCookies[Browser.XsrfCookie].ToLowerInvariant());
        Assert.Contains("secure", browser.RawSetCookies[Browser.XsrfCookie].ToLowerInvariant());
    }

    // --- S1: CSRF on every state-changing call, including sign-in ---

    [Fact]
    public async Task Every_write_needs_the_xsrf_header_to_match_the_cookie()
    {
        var (browser, _, _) = await SignedInAsync();
        var token = browser.Cookie(Browser.XsrfCookie)!;

        var missing = await browser.SendAsync(HttpMethod.Post, "/api/v1/session/lock", xsrf: false);
        var wrong = await browser.SendAsync(HttpMethod.Post, "/api/v1/session/lock", xsrf: false, tweak: r => r.Headers.Add("X-XSRF-TOKEN", token + "x"));
        var delete = await browser.SendAsync(HttpMethod.Delete, "/api/v1/session", xsrf: false);
        var signIn = await browser.SendAsync(HttpMethod.Post, "/api/v1/session", new { userName = "s01.nurse", password = SessionEnvironment.Password, pin = "4821" }, xsrf: false);
        var good = await browser.SendAsync(HttpMethod.Post, "/api/v1/session/lock");

        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal("csrf", await Browser.CodeAsync(missing));
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, signIn.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, good.StatusCode);
    }

    [Fact]
    public async Task Writes_that_are_not_json_are_rejected()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);
        await browser.GetAsync("/api/v1/session");

        var form = await browser.SendAsync(HttpMethod.Post, "/api/v1/session", tweak: r =>
            r.Content = new StringContent("userName=s01.nurse&password=x&pin=4821", Encoding.UTF8, new MediaTypeHeaderValue("application/x-www-form-urlencoded")));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, form.StatusCode);
    }

    // --- N18: 15-minute idle, reset only by X-User-Activity ---

    [Fact]
    public async Task Idle_for_fifteen_minutes_needs_a_pin_and_only_user_activity_resets_the_timer()
    {
        var (browser, _, _) = await SignedInAsync();

        env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(14);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/session")).StatusCode);      // the sync worker's call: no reset
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/session", activity: true)).StatusCode); // a user action: resets
        env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(14);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/session")).StatusCode);
        env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(2);

        var idle = await browser.GetAsync("/api/v1/session", activity: true);
        Assert.Equal(HttpStatusCode.Unauthorized, idle.StatusCode);
        Assert.Equal("session_idle", await Browser.CodeAsync(idle));
    }

    [Fact]
    public async Task Calls_without_the_activity_header_never_extend_the_session()
    {
        var (browser, _, _) = await SignedInAsync();

        for (var i = 0; i < 4; i++)
        {
            env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(4);
            await browser.GetAsync("/api/v1/session");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/session")).StatusCode);
    }

    [Fact]
    public async Task A_resume_with_the_pin_restarts_the_idle_timer()
    {
        var (browser, _, staff) = await SignedInAsync();
        env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(16);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/session")).StatusCode);

        var resumed = await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "4821" });

        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/session")).StatusCode);
    }

    [Fact]
    public async Task A_resume_for_someone_with_no_shift_on_this_device_says_so_and_is_not_a_wrong_pin()
    {
        var (browser, _, _) = await SignedInAsync();

        var resumed = await browser.PostAsync("/api/v1/session/resume", new { staffId = Guid.NewGuid(), pin = "4821" });

        Assert.Equal(HttpStatusCode.Unauthorized, resumed.StatusCode);
        Assert.Equal("no_shift", (await Browser.JsonAsync(resumed)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_shift_ends_after_twelve_hours_whatever_the_activity()
    {
        var (browser, _, _) = await SignedInAsync();
        for (var i = 0; i < 51; i++) // 51 × 14 min = 11 h 54 min, never idle
        {
            env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(14);
            Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/session", activity: true)).StatusCode);
        }

        env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(14);

        var expired = await browser.GetAsync("/api/v1/session", activity: true);
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal("session_expired", await Browser.CodeAsync(expired));
    }

    // --- resume, PIN lockout, switching ---

    [Fact]
    public async Task Five_wrong_pins_block_resume_until_a_new_password_sign_in()
    {
        var (browser, _, staff) = await SignedInAsync();
        var userName = SessionEnvironment.UserName(staff);

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "0000" })).StatusCode);
        }

        Assert.Equal((HttpStatusCode)423, (await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "0000" })).StatusCode);
        Assert.Equal((HttpStatusCode)423, (await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "4821" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(userName, pin: "7359")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "7359" })).StatusCode);
    }

    [Fact]
    public async Task Resume_switches_between_staff_signed_in_on_the_same_device()
    {
        var (browser, _, first) = await SignedInAsync();
        var second = await env.NewStaffAsync("DEO", SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(second), pin: "1357")).StatusCode);
        Assert.Equal(second, (await Browser.JsonAsync(await browser.GetAsync("/api/v1/session"))).GetProperty("staffId").GetGuid());

        var wrongPin = await browser.PostAsync("/api/v1/session/resume", new { staffId = first, pin = "1357" });
        var switched = await browser.PostAsync("/api/v1/session/resume", new { staffId = first, pin = "4821" });

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        Assert.Equal(first, (await Browser.JsonAsync(await browser.GetAsync("/api/v1/session"))).GetProperty("staffId").GetGuid());
    }

    [Fact]
    public async Task Resume_for_someone_not_signed_in_on_this_device_fails_like_a_wrong_pin()
    {
        var (browser, _, _) = await SignedInAsync();

        var response = await browser.PostAsync("/api/v1/session/resume", new { staffId = SeededNurse, pin = "4821" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_central_laptop_resumes_with_the_password_not_a_pin()
    {
        var (browser, _, staff) = await SignedInAsync("Coordinator", "laptop", SessionEnvironment.TotpSecret);

        var pin = await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "4821" });
        var password = await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, password = SessionEnvironment.Password });

        Assert.Equal(HttpStatusCode.BadRequest, pin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, password.StatusCode);
    }

    // --- revocation: access ends at once ---

    [Fact]
    public async Task A_revoked_device_loses_access_on_its_next_call()
    {
        var (browser, deviceId, _) = await SignedInAsync();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/session")).StatusCode);

        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.device set revoked_at = now() where id = '{deviceId}'");

        var response = await browser.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("device_revoked", await Browser.CodeAsync(response));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.SignInAsync("s01.nurse")).StatusCode);
    }

    [Fact]
    public async Task A_deactivated_user_loses_access_on_the_next_call_and_cannot_resume()
    {
        var (browser, _, staff) = await SignedInAsync();

        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.staff set is_active = false where id = '{staff}'");

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "4821" })).StatusCode);
    }

    [Fact]
    public async Task A_role_that_ends_takes_the_session_with_it()
    {
        var (browser, _, staff) = await SignedInAsync();

        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.staff_role set valid_to = '2026-10-25 09:00+05:30' where staff_id = '{staff}'");

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/session")).StatusCode);
    }

    [Fact]
    public async Task Signing_out_ends_the_session_and_a_copied_cookie_stops_working()
    {
        var (browser, _, _) = await SignedInAsync();
        var copy = env.NewBrowser();
        copy.SetCookie(Browser.DeviceCookie, browser.Cookie(Browser.DeviceCookie)!);
        copy.SetCookie(Browser.SessionCookie, browser.Cookie(Browser.SessionCookie)!);
        Assert.Equal(HttpStatusCode.OK, (await copy.GetAsync("/api/v1/session")).StatusCode);

        var signOut = await browser.SendAsync(HttpMethod.Delete, "/api/v1/session");

        Assert.Equal(HttpStatusCode.NoContent, signOut.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await copy.GetAsync("/api/v1/session")).StatusCode);
    }

    [Fact]
    public async Task A_central_user_can_lock_and_sign_out_too()
    {
        var (browser, _, _) = await SignedInAsync("Coordinator", "laptop", SessionEnvironment.TotpSecret);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/v1/session/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(HttpMethod.Delete, "/api/v1/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/session")).StatusCode);
    }

    [Fact]
    public async Task A_session_cookie_only_works_on_the_device_it_was_issued_to()
    {
        var (browser, _, _) = await SignedInAsync();
        var (other, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);
        other.SetCookie(Browser.SessionCookie, browser.Cookie(Browser.SessionCookie)!);

        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/v1/session")).StatusCode);
    }

    // --- audit and logs ---

    [Fact]
    public async Task Sign_in_pin_failures_lock_and_sign_out_are_audited_without_any_secret()
    {
        var (browser, deviceId, staff) = await SignedInAsync();
        var sessionToken = browser.Cookie(Browser.SessionCookie)!;
        await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "9999" });
        await browser.PostAsync("/api/v1/session/lock");
        await browser.SendAsync(HttpMethod.Delete, "/api/v1/session");

        var actions = await env.ScalarAsync($"""
            select string_agg(action, ',' order by at, action) from audit.audit_log where device_id = '{deviceId}' and action like 'session.%'
            """);
        var everything = await env.ScalarAsync($"select string_agg(coalesce(before::text, '') || coalesce(after::text, ''), ' ') from audit.audit_log where device_id = '{deviceId}'");

        Assert.Contains("session.sign_in", actions);
        Assert.Contains("session.pin_failed", actions);
        Assert.Contains("session.lock", actions);
        Assert.Contains("session.sign_out", actions);
        Assert.DoesNotContain("4821", everything);
        Assert.DoesNotContain("9999", everything);
        Assert.DoesNotContain(SessionEnvironment.Password, everything);
        Assert.DoesNotContain(sessionToken, everything);
        Assert.DoesNotContain(SessionEnvironment.HashOf(sessionToken), everything);
    }

    [Fact]
    public async Task A_failed_sign_in_is_audited_with_the_device_and_no_password()
    {
        var (browser, deviceId) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);
        await browser.SignInAsync("s01.nurse", password: "Tried-This-Password-9");

        var row = await env.ScalarAsync($"select string_agg(action || coalesce(after::text, ''), ' ') from audit.audit_log where device_id = '{deviceId}'");

        Assert.Contains("session.sign_in_failed", row);
        Assert.DoesNotContain("Tried-This-Password-9", row);
    }

    [Fact]
    public async Task No_pin_password_totp_or_cookie_value_reaches_the_logs()
    {
        var logs = new LogCapture();
        await using var api = env.Create(logs: logs);
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, api: api);
        var credential = browser.Cookie(Browser.DeviceCookie)!;
        var staff = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);

        await browser.SignInAsync(SessionEnvironment.UserName(staff), pin: "6173", password: "Wrong-Logged-Pass-7");
        await browser.SignInAsync(SessionEnvironment.UserName(staff), pin: "6173");
        await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "5555" });
        var session = browser.Cookie(Browser.SessionCookie)!;

        var all = string.Join('\n', logs.Lines);
        Assert.NotEmpty(logs.Lines);
        foreach (var secret in new[] { "6173", "5555", "Wrong-Logged-Pass-7", SessionEnvironment.Password, session, credential })
        {
            Assert.DoesNotContain(secret, all);
        }
    }

    // --- the live hub ---

    [Fact]
    public async Task The_hub_needs_a_session_and_the_xsrf_header_and_holds_no_request_transaction()
    {
        var (browser, _, _) = await SignedInAsync();
        var anonymous = env.NewBrowser();
        const string Negotiate = "/api/v1/hubs/live/negotiate?negotiateVersion=1";

        var denied = await anonymous.SendAsync(HttpMethod.Post, Negotiate);
        var noXsrf = await browser.SendAsync(HttpMethod.Post, Negotiate, xsrf: false);
        var negotiated = await browser.SendAsync(HttpMethod.Post, Negotiate);

        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, noXsrf.StatusCode);
        Assert.Equal(HttpStatusCode.OK, negotiated.StatusCode);
        Assert.Equal("0", await env.ScalarAsync("""
            select count(*) from pg_stat_activity where usename = 'triagehub_app' and datname = current_database() and state like 'idle in transaction%'
            """));
    }

    [Fact]
    public async Task An_open_connections_session_is_rechecked_so_revocation_and_sign_out_end_it()
    {
        var validator = env.Api.Services.GetRequiredService<ISessionValidator>();
        var (browser, deviceId, staff) = await SignedInAsync();
        var sessionId = Guid.Parse(await env.ScalarAsync($"select id from identity.device_session where device_id = '{deviceId}' and staff_id = '{staff}'"));
        var ct = TestContext.Current.CancellationToken;
        Assert.True(await validator.IsStillValidAsync(sessionId, ct));

        env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(16);
        Assert.False(await validator.IsStillValidAsync(sessionId, ct)); // idle: the hub does not count as activity
        await browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "4821" });
        Assert.True(await validator.IsStillValidAsync(sessionId, ct));

        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.device set revoked_at = now() where id = '{deviceId}'");
        Assert.False(await validator.IsStillValidAsync(sessionId, ct));
    }

    [Fact]
    public async Task Parallel_wrong_pins_are_all_counted_and_the_fifth_blocks_the_rest()
    {
        var (browser, deviceId, staff) = await SignedInAsync();
        await browser.GetAsync("/api/v1/session");

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => browser.PostAsync("/api/v1/session/resume", new { staffId = staff, pin = "0000" })));

        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
        Assert.Equal(4, responses.Count(r => (int)r.StatusCode == 423));
        Assert.Equal("5", await env.ScalarAsync($"select pin_failures from identity.device_session where device_id = '{deviceId}' and staff_id = '{staff}'"));
    }
}
