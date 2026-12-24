using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>S18 setup (ADR 0036): the central admin adds people, changes roles, resets passwords and blocks access.</summary>
public sealed class SetupTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly Guid Site1 = SessionEnvironment.Site1;

    [Fact]
    public async Task A_new_nurse_signs_in_with_the_password_that_was_shown_once()
    {
        var admin = await env.CentralAsync("Admin");
        var name = $"asha.{Guid.NewGuid():N}"[..20];
        var (id, password) = await AddAsync(admin, name, ["Nurse"], Site1);
        Assert.Matches("^([a-z2-9]{4}-){3}[a-z2-9]{4}$", password);

        var (tablet, _) = await env.DeviceBrowserAsync(Site1, "tablet");
        Assert.Equal(HttpStatusCode.Created, (await tablet.SignInAsync(name, password: password)).StatusCode);
        var row = await StaffAsync(admin, id);
        Assert.Equal((true, true, "Nurse"), (row.GetProperty("isActive").GetBoolean(), row.GetProperty("hasPassword").GetBoolean(), row.GetProperty("roles")[0].GetString()));
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("lastShiftAt").ValueKind);
        Assert.Equal("user_name_taken", await CodeAsync(await PostStaffAsync(admin, name, ["Nurse"], Site1), HttpStatusCode.Conflict));

        // The password is nowhere but in that one answer.
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from audit.audit_log where before::text || after::text like '%{password}%'"));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from identity.staff where password_hash like '%{password}%'"));
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from audit.audit_log where action = 'staff.created' and entity_id = '{id}' and actor_id is not null and after->'roles' = '[\"Nurse\"]'"));
    }

    [Fact]
    public async Task A_changed_role_a_new_password_and_a_block_each_end_the_open_shift_at_once()
    {
        var admin = await env.CentralAsync("Admin");
        var name = $"anil.{Guid.NewGuid():N}"[..20];
        var (id, password) = await AddAsync(admin, name, ["Nurse"], Site1);
        var (tablet, _) = await env.DeviceBrowserAsync(Site1, "tablet");

        Assert.Equal(HttpStatusCode.Created, (await tablet.SignInAsync(name, password: password)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/staff/{id}/roles", new { roles = new[] { "Doctor" }, siteId = Site1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tablet.GetAsync("/api/v1/board")).StatusCode);
        Assert.Equal("2", await env.ScalarAsync($"select count(*) from identity.staff_role where staff_id = '{id}'")); // the old role stays, with its end
        Assert.Equal(HttpStatusCode.Created, (await tablet.SignInAsync(name, password: password)).StatusCode);

        var reset = await admin.PostAsync($"/api/v1/admin/staff/{id}/password");
        var fresh = (await Browser.JsonAsync(reset)).GetProperty("password").GetString()!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await tablet.GetAsync("/api/v1/board")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tablet.SignInAsync(name, password: password)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await tablet.SignInAsync(name, password: fresh)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await ActiveAsync(admin, id, false)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tablet.GetAsync("/api/v1/board")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tablet.SignInAsync(name, password: fresh)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ActiveAsync(admin, id, true)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await tablet.SignInAsync(name, password: fresh)).StatusCode);
    }

    [Theory]
    [InlineData("ab", "Nurse", true, "invalid_staff")]
    [InlineData("two words", "Nurse", true, "invalid_staff")]
    [InlineData("good.name", "Nurse", false, "invalid_roles")] // a hospital role without a hospital
    [InlineData("good.name", "Admin", true, "invalid_roles")] // a central role at one hospital
    [InlineData("good.name", "Root", false, "invalid_roles")]
    public async Task A_person_that_makes_no_sense_is_refused(string userName, string role, bool atSite, string code) =>
        Assert.Equal(code, await CodeAsync(await PostStaffAsync(await env.CentralAsync("Admin"), userName, [role], atSite ? Site1 : null), HttpStatusCode.BadRequest));

    [Fact]
    public async Task Two_admins_cannot_block_each_other_out_and_nobody_changes_their_own_access()
    {
        var (first, second) = (await env.CentralAsync("Admin"), await env.CentralAsync("Admin"));
        var (one, two) = (await SelfAsync(first), await SelfAsync(second));
        Assert.Equal("not_yourself", await CodeAsync(await ActiveAsync(first, one, false), HttpStatusCode.Conflict));
        Assert.Equal("not_yourself", await CodeAsync(
            await first.SendAsync(HttpMethod.Put, $"/api/v1/admin/staff/{one}/roles", new { roles = new[] { "PI" } }), HttpStatusCode.Conflict));

        await Task.WhenAll(ActiveAsync(first, two, false), ActiveAsync(second, one, false));
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from identity.staff where id in ('{one}', '{two}') and is_active"));
    }

    [Fact]
    public async Task An_unknown_person_is_not_found()
    {
        var admin = await env.CentralAsync("Admin");
        var nobody = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await ActiveAsync(admin, nobody, false)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/admin/staff/{nobody}/password")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/staff/{nobody}/roles", new { roles = new[] { "PI" } })).StatusCode);
    }

    [Fact]
    public async Task Only_the_central_admin_sets_up_people_and_hospitals()
    {
        var staff = await env.NewStaffAsync("Admin", Site1);
        var (siteAdmin, _) = await env.DeviceBrowserAsync(Site1, "laptop");
        Assert.Equal(HttpStatusCode.Created, (await siteAdmin.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        var pi = await env.CentralAsync("PI");
        foreach (var browser in new[] { siteAdmin, pi })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/api/v1/admin/setup")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/api/v1/admin/sites")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await PostStaffAsync(browser, "good.name", ["Admin"], null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync($"/api/v1/admin/staff/{staff}/totp")).StatusCode);
        }

        // An admin of one hospital makes device codes for that hospital only.
        Assert.Equal(HttpStatusCode.Created, (await siteAdmin.PostAsync("/api/v1/admin/enrolment-codes", new { siteId = Site1, kind = "desk" })).StatusCode);
        Assert.Equal("other_site", await CodeAsync(
            await siteAdmin.PostAsync("/api/v1/admin/enrolment-codes", new { siteId = Site(2), kind = "desk" }), HttpStatusCode.Forbidden));
        Assert.Equal("other_site", await CodeAsync(
            await siteAdmin.PostAsync("/api/v1/admin/display-pairings", new { code = "123456", siteId = Site(2), kind = "display" }), HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task A_hospital_gets_a_new_name_and_keeps_its_code()
    {
        var admin = await env.CentralAsync("Admin");
        var id = Site(7);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/sites/{id}", new { name = "Hill hospital", district = " " })).StatusCode);
        var site = (await Browser.JsonAsync(await admin.GetAsync("/api/v1/admin/sites"))).EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == id);
        Assert.Equal(("S07", "Hill hospital", null), (site.GetProperty("code").GetString(), site.GetProperty("name").GetString(), site.GetProperty("district").GetString()));
        Assert.Equal("invalid_site", await CodeAsync(await admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/sites/{id}", new { name = "" }), HttpStatusCode.BadRequest));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/sites/{Guid.NewGuid()}", new { name = "No such" })).StatusCode);
    }

    private static Guid Site(int n) => Guid.Parse($"01930000-0000-7000-8000-{n:D12}");

    private static Task<HttpResponseMessage> PostStaffAsync(Browser admin, string userName, string[] roles, Guid? siteId) =>
        admin.PostAsync("/api/v1/admin/staff", new { userName, displayName = "Test person", roles, siteId });

    private static async Task<(Guid Id, string Password)> AddAsync(Browser admin, string userName, string[] roles, Guid? siteId)
    {
        var response = await PostStaffAsync(admin, userName, roles, siteId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await Browser.JsonAsync(response);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("password").GetString()!);
    }

    private static Task<HttpResponseMessage> ActiveAsync(Browser admin, Guid id, bool active) =>
        admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/staff/{id}/active", new { active });

    private static async Task<JsonElement> StaffAsync(Browser admin, Guid id) =>
        (await Browser.JsonAsync(await admin.GetAsync("/api/v1/admin/setup"))).GetProperty("staff").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == id);

    private static async Task<Guid> SelfAsync(Browser admin) =>
        (await Browser.JsonAsync(await admin.GetAsync("/api/v1/admin/setup"))).GetProperty("staff").EnumerateArray()
            .Single(s => s.GetProperty("self").GetBoolean()).GetProperty("id").GetGuid();

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        return await Browser.CodeAsync(response);
    }
}
