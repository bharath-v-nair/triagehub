using System.Net;
using TriageHub.Modules.Identity.Internal;

namespace TriageHub.Integration.Tests;

/// <summary>Device enrolment with a one-time code, display pairing, and TOTP enrolment (ADR 0009).</summary>
public sealed class DeviceEnrolmentTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private async Task<Browser> AdminAsync()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync("Admin", null, SessionEnvironment.TotpSecret);
        var signIn = await browser.PostAsync("/api/v1/session", new
        {
            userName = SessionEnvironment.UserName(staff),
            password = SessionEnvironment.Password,
            totp = SessionEnvironment.TotpAt(env.Clock.GetUtcNow()),
        });
        Assert.Equal(HttpStatusCode.Created, signIn.StatusCode);
        return browser;
    }

    private async Task<string> NewCodeAsync(Browser admin, string kind = "tablet")
    {
        var created = await admin.PostAsync("/api/v1/admin/enrolment-codes", new { siteId = SessionEnvironment.Site1, kind, label = "Triage tablet 3" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await Browser.JsonAsync(created)).GetProperty("code").GetString()!;
    }

    [Fact]
    public async Task An_admin_makes_a_one_time_code_and_the_device_enrols_with_it()
    {
        var admin = await AdminAsync();
        var code = await NewCodeAsync(admin);
        var device = env.NewBrowser();

        var enrolled = await device.PostAsync("/api/v1/devices/enrol", new { code });

        Assert.Equal(HttpStatusCode.Created, enrolled.StatusCode);
        var body = await Browser.JsonAsync(enrolled);
        Assert.Equal("tablet", body.GetProperty("kind").GetString());
        Assert.Equal(SessionEnvironment.Site1, body.GetProperty("siteId").GetGuid());
        var cookie = device.RawSetCookies[Browser.DeviceCookie].ToLowerInvariant();
        Assert.Contains("httponly", cookie);
        Assert.Contains("secure", cookie);
        Assert.Contains("samesite=strict", cookie);
        Assert.Equal(HttpStatusCode.Created, (await device.SignInAsync("s01.nurse")).StatusCode);

        // The device keeps only a hash of its credential; the table keeps only a hash of the code.
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from identity.device where credential_hash = '{device.Cookie(Browser.DeviceCookie)}'"));
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from identity.device where credential_hash = '{SessionEnvironment.HashOf(device.Cookie(Browser.DeviceCookie)!)}'"));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from identity.device_enrolment where code_hash = '{code}'"));
        var deviceId = body.GetProperty("deviceId").GetGuid();
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from audit.audit_log where action = 'device.enrolled' and entity_id = '{deviceId}'"));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from audit.audit_log where (before::text || after::text) like '%{code}%' or (before::text || after::text) like '%{device.Cookie(Browser.DeviceCookie)}%'"));
    }

    [Fact]
    public async Task A_code_works_once()
    {
        var code = await NewCodeAsync(await AdminAsync());

        Assert.Equal(HttpStatusCode.Created, (await env.NewBrowser().PostAsync("/api/v1/devices/enrol", new { code })).StatusCode);
        var again = await env.NewBrowser().PostAsync("/api/v1/devices/enrol", new { code });

        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("code_invalid", await Browser.CodeAsync(again));
    }

    [Fact]
    public async Task A_code_expires_after_fifteen_minutes_and_a_wrong_code_looks_the_same()
    {
        var code = await NewCodeAsync(await AdminAsync());
        var device = env.NewBrowser();

        var wrong = await device.PostAsync("/api/v1/devices/enrol", new { code = "0000000000" });
        env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(16);
        var expired = await device.PostAsync("/api/v1/devices/enrol", new { code });

        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal(await Browser.CodeAsync(wrong), await Browser.CodeAsync(expired));
        Assert.Null(device.Cookie(Browser.DeviceCookie));
    }

    [Fact]
    public async Task Only_an_admin_makes_codes()
    {
        var (nurse, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);
        var staff = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        await nurse.SignInAsync(SessionEnvironment.UserName(staff));
        var body = new { siteId = SessionEnvironment.Site1, kind = "tablet", label = "x" };

        Assert.Equal(HttpStatusCode.Forbidden, (await nurse.PostAsync("/api/v1/admin/enrolment-codes", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await env.NewBrowser().PostAsync("/api/v1/admin/enrolment-codes", body)).StatusCode);
    }

    [Fact]
    public async Task Revoking_the_enrolled_device_ends_its_sessions()
    {
        var admin = await AdminAsync();
        var device = env.NewBrowser();
        await device.PostAsync("/api/v1/devices/enrol", new { code = await NewCodeAsync(admin) });
        var staff = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        await device.SignInAsync(SessionEnvironment.UserName(staff));

        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.device set revoked_at = now() where credential_hash = '{SessionEnvironment.HashOf(device.Cookie(Browser.DeviceCookie)!)}'");

        Assert.Equal(HttpStatusCode.Unauthorized, (await device.GetAsync("/api/v1/session")).StatusCode);
    }

    [Fact]
    public async Task A_display_shows_a_code_an_admin_types_and_then_collects_its_credential_once()
    {
        var admin = await AdminAsync();
        var display = env.NewBrowser();

        var started = await display.PostAsync("/api/v1/display/pairing");
        var pairing = await Browser.JsonAsync(started);
        var id = pairing.GetProperty("pairingId").GetGuid();
        var code = pairing.GetProperty("code").GetString()!;
        var secret = pairing.GetProperty("pollSecret").GetString()!;
        Action<HttpRequestMessage> withSecret = r => r.Headers.Add("X-Pairing-Secret", secret);

        var waiting = await display.SendAsync(HttpMethod.Get, $"/api/v1/display/pairing/{id}", xsrf: false, tweak: withSecret);
        var wrongSecret = await display.SendAsync(HttpMethod.Get, $"/api/v1/display/pairing/{id}", xsrf: false, tweak: r => r.Headers.Add("X-Pairing-Secret", "nope"));
        var bound = await admin.PostAsync("/api/v1/admin/display-pairings", new { code, siteId = SessionEnvironment.Site1, kind = "display", label = "Waiting room TV" });
        var collected = await display.SendAsync(HttpMethod.Get, $"/api/v1/display/pairing/{id}", xsrf: false, tweak: withSecret);
        var again = await display.SendAsync(HttpMethod.Get, $"/api/v1/display/pairing/{id}", xsrf: false, tweak: withSecret);

        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        Assert.Equal(6, code.Length);
        Assert.Equal(HttpStatusCode.Accepted, waiting.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongSecret.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, bound.StatusCode);
        Assert.Equal(HttpStatusCode.OK, collected.StatusCode);
        Assert.Equal("display", (await Browser.JsonAsync(collected)).GetProperty("kind").GetString());
        Assert.NotNull(display.Cookie(Browser.DeviceCookie));
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        var screen = await Browser.JsonAsync(await display.GetAsync("/api/v1/session"));
        Assert.Equal("display", screen.GetProperty("deviceKind").GetString());
        Assert.False(screen.TryGetProperty("staffId", out _));
        Assert.Equal(HttpStatusCode.Forbidden, (await display.SignInAsync("s01.nurse")).StatusCode);
    }

    [Fact]
    public async Task An_admin_binds_a_screen_only_as_the_kind_it_is_so_a_wall_board_never_pairs_as_the_waiting_room_display()
    {
        var admin = await AdminAsync();
        var tv = env.NewBrowser();
        var started = await Browser.JsonAsync(await tv.PostAsync("/api/v1/display/pairing", new { kind = "wall_board" }));
        var id = started.GetProperty("pairingId").GetGuid();
        var code = started.GetProperty("code").GetString()!;
        var secret = started.GetProperty("pollSecret").GetString()!;

        var noKind = await admin.PostAsync("/api/v1/admin/display-pairings", new { code, siteId = SessionEnvironment.Site1, label = "Waiting room TV" });
        var asDisplay = await admin.PostAsync("/api/v1/admin/display-pairings", new { code, siteId = SessionEnvironment.Site1, kind = "display", label = "Waiting room TV" });
        var waiting = await tv.SendAsync(HttpMethod.Get, $"/api/v1/display/pairing/{id}", xsrf: false, tweak: r => r.Headers.Add("X-Pairing-Secret", secret));

        Assert.Equal(HttpStatusCode.BadRequest, noKind.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, asDisplay.StatusCode);
        Assert.Equal("kind_mismatch", await Browser.CodeAsync(asDisplay));
        Assert.Equal(HttpStatusCode.Accepted, waiting.StatusCode);
    }

    [Fact]
    public async Task A_pairing_code_that_matches_nothing_is_refused()
    {
        var admin = await AdminAsync();

        var response = await admin.PostAsync("/api/v1/admin/display-pairings", new { code = "000000", siteId = SessionEnvironment.Site1, kind = "display", label = "x" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task After_ten_wrong_codes_a_person_waits_and_another_admin_does_not()
    {
        async Task<Browser> NewAdminAsync()
        {
            var staff = await env.NewStaffAsync("Admin", SessionEnvironment.Site1);
            var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "desk");
            Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
            return browser;
        }

        var (guesser, other) = (await NewAdminAsync(), await NewAdminAsync());
        var (_, code, _) = await StartPairingAsync(env.NewBrowser());
        Task<HttpResponseMessage> TypeAsync(Browser admin, string typed) =>
            admin.PostAsync("/api/v1/admin/display-pairings", new { code = typed, siteId = SessionEnvironment.Site1, kind = "display", label = "x" });
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal("code_invalid", await Browser.CodeAsync(await TypeAsync(guesser, $"wrong{i}")));
        }

        // Also the right code: the answer must not tell a guesser that it was one.
        var stopped = await TypeAsync(guesser, code);
        Assert.Equal((HttpStatusCode.TooManyRequests, "too_many_codes"), (stopped.StatusCode, await Browser.CodeAsync(stopped)));
        Assert.Equal(HttpStatusCode.NoContent, (await TypeAsync(other, code)).StatusCode);
    }

    [Fact]
    public void A_wrong_code_counts_for_fifteen_minutes_and_a_right_one_does_not_count()
    {
        var clock = new TestClock();
        var (codes, person) = (new WrongCodes(clock), Guid.NewGuid());
        for (var i = 0; i < 30; i++)
        {
            Assert.True(codes.TryStart(person));
            codes.Right(person);
        }

        Assert.All(Enumerable.Range(0, 10), _ => Assert.True(codes.TryStart(person)));
        Assert.False(codes.TryStart(person));
        clock.Now += TimeSpan.FromMinutes(15);
        Assert.True(codes.TryStart(person));
    }

    private static async Task<(Guid Id, string Code, Action<HttpRequestMessage> Secret)> StartPairingAsync(Browser tv)
    {
        var started = await Browser.JsonAsync(await tv.PostAsync("/api/v1/display/pairing", new { kind = "display" }));
        var secret = started.GetProperty("pollSecret").GetString()!;
        return (started.GetProperty("pairingId").GetGuid(), started.GetProperty("code").GetString()!, r => r.Headers.Add("X-Pairing-Secret", secret));
    }

    private static Task<HttpResponseMessage> BindAsync(Browser admin, string code, Guid? site = null) =>
        admin.PostAsync("/api/v1/admin/display-pairings", new { code, siteId = site ?? SessionEnvironment.Site1, kind = "display", label = "Waiting room TV" });

    [Fact]
    public async Task A_display_code_binds_one_screen_once_even_before_the_screen_has_collected_it()
    {
        var admin = await AdminAsync();
        var tv = env.NewBrowser();
        var (id, code, secret) = await StartPairingAsync(tv);

        var first = await BindAsync(admin, code);
        var beforeCollected = await BindAsync(admin, code);
        var collected = await tv.SendAsync(HttpMethod.Get, $"/api/v1/display/pairing/{id}", xsrf: false, tweak: secret);
        var afterCollected = await BindAsync(admin, code);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, collected.StatusCode);
        foreach (var refused in new[] { beforeCollected, afterCollected })
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Equal("code_invalid", await Browser.CodeAsync(refused));
        }

        // The display reads its own hospital's tokens and nothing of the staff's.
        Assert.Equal(HttpStatusCode.OK, (await tv.GetAsync("/api/v1/display")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tv.GetAsync("/api/v1/board")).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_expired_display_code_starts_no_screen(bool approvedInTime)
    {
        var admin = await AdminAsync();
        var tv = env.NewBrowser();
        var (id, code, secret) = await StartPairingAsync(tv);
        if (approvedInTime)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await BindAsync(admin, code)).StatusCode);
        }

        env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(16);
        var late = await BindAsync(await AdminAsync(), code); // the first admin's session has idled out by now
        var poll = await tv.SendAsync(HttpMethod.Get, $"/api/v1/display/pairing/{id}", xsrf: false, tweak: secret);

        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        Assert.Equal("code_invalid", await Browser.CodeAsync(late));
        Assert.Equal(HttpStatusCode.NotFound, poll.StatusCode);
        Assert.Null(tv.Cookie(Browser.DeviceCookie));
    }

    [Fact]
    public async Task Staff_without_the_admin_role_cannot_approve_a_display_and_the_refusal_leaves_the_code_usable()
    {
        var admin = await AdminAsync();
        var tv = env.NewBrowser();
        var (id, code, secret) = await StartPairingAsync(tv);
        var (nurse, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);
        await nurse.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync("Nurse", SessionEnvironment.Site1)));

        Assert.Equal(HttpStatusCode.Forbidden, (await BindAsync(nurse, code)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await BindAsync(env.NewBrowser(), code)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await tv.SendAsync(HttpMethod.Get, $"/api/v1/display/pairing/{id}", xsrf: false, tweak: secret)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await BindAsync(admin, code)).StatusCode);
    }

    [Fact]
    public async Task An_admin_enrols_a_totp_secret_for_a_central_user_who_can_then_sign_in()
    {
        var admin = await AdminAsync();
        var staff = await env.NewStaffAsync("Analyst", null);

        var enrolled = await admin.PostAsync($"/api/v1/admin/staff/{staff}/totp");

        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var body = await Browser.JsonAsync(enrolled);
        var secret = body.GetProperty("secret").GetString()!;
        Assert.StartsWith("otpauth://totp/", body.GetProperty("otpauthUri").GetString());
        var (laptop, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var signIn = await laptop.PostAsync("/api/v1/session", new
        {
            userName = SessionEnvironment.UserName(staff),
            password = SessionEnvironment.Password,
            totp = SessionEnvironment.TotpAt(env.Clock.GetUtcNow(), secret),
        });
        Assert.Equal(HttpStatusCode.Created, signIn.StatusCode);
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from audit.audit_log where action = 'staff.totp_enrolled' and entity_id = '{staff}'"));
        Assert.NotEqual("", await env.ScalarAsync($"select totp_step from identity.staff where id = '{staff}'"));

        // A new key starts afresh: its code works in the same half minute.
        var second = (await Browser.JsonAsync(await admin.PostAsync($"/api/v1/admin/staff/{staff}/totp"))).GetProperty("secret").GetString()!;
        Assert.Equal(HttpStatusCode.Created, (await laptop.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(env.Clock.GetUtcNow(), second))).StatusCode);
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from audit.audit_log where (before::text || after::text) like '%{secret}%'"));
    }

    [Fact]
    public async Task Totp_enrolment_is_for_central_roles_only_and_for_admins_only()
    {
        var admin = await AdminAsync();
        var nurse = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        var (tablet, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);
        var site = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        await tablet.SignInAsync(SessionEnvironment.UserName(site));

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"/api/v1/admin/staff/{nurse}/totp")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tablet.PostAsync($"/api/v1/admin/staff/{nurse}/totp")).StatusCode);
    }
}
