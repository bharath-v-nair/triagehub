using System.Net;
using System.Text.Json;
using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>ADR 0049: an admin of one hospital manages the people and devices of that hospital; the server and the database both refuse another one.</summary>
public sealed class HospitalAdminTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly Guid Site1 = SessionEnvironment.Site1;
    private static readonly Guid Site2 = Guid.Parse("01930000-0000-7000-8000-000000000002");

    [Fact]
    public async Task The_central_admin_makes_a_hospital_admin_who_then_runs_the_hospital()
    {
        var central = await env.CentralAsync("Admin");
        var (adminId, password) = await AddAsync(central, ["Admin"], Site1);
        var (admin, _) = await env.DeviceBrowserAsync(Site1, "laptop");
        Assert.Equal(HttpStatusCode.Created, (await admin.SignInAsync(await UserNameAsync(adminId), password: password)).StatusCode);

        var (nurse, first) = await AddAsync(admin, ["Nurse"], Site1);
        var (tablet, _) = await env.DeviceBrowserAsync(Site1, "tablet");
        Assert.Equal(HttpStatusCode.Created, (await tablet.SignInAsync(await UserNameAsync(nurse), password: first)).StatusCode);

        // A new password ends the shift; then another role, a block and an unblock.
        var reset = await admin.PostAsync($"/api/v1/admin/staff/{nurse}/password");
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tablet.GetAsync("/api/v1/board")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await RolesAsync(admin, nurse, ["Doctor"], Site1)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ActiveAsync(admin, nurse, false)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ActiveAsync(admin, nurse, true)).StatusCode);
        Assert.Equal("5", await env.ScalarAsync($"select count(*) from audit.audit_log where entity_id = '{nurse}' and actor_id = '{adminId}' and site_id = '{Site1}'"));

        // The hospital's devices.
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/v1/admin/enrolment-codes", new { siteId = Site1, kind = "desk" })).StatusCode);
        var pairing = await Browser.JsonAsync(await env.NewBrowser().PostAsync("/api/v1/display/pairing", new { kind = "wall_board" }));
        var code = pairing.GetProperty("code").GetString();
        Assert.Equal("kind_mismatch", await CodeAsync(
            await admin.PostAsync("/api/v1/admin/display-pairings", new { code, siteId = Site1, kind = "display" }), HttpStatusCode.BadRequest));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync("/api/v1/admin/display-pairings", new { code, siteId = Site1, kind = "wall_board" })).StatusCode);
        var (_, device) = await env.DeviceBrowserAsync(Site1, "tablet");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/admin/devices/{device}/revoke")).StatusCode);
    }

    [Fact]
    public async Task The_lists_hold_one_hospital_only()
    {
        var admin = await SiteAdminAsync(Site1);
        var (own, other) = (await env.NewStaffAsync("Nurse", Site1), await env.NewStaffAsync("Nurse", Site2));
        var colleague = await env.NewStaffAsync("Admin", Site1);
        await env.DeviceBrowserAsync(Site2, "tablet");

        var setup = await Browser.JsonAsync(await admin.GetAsync("/api/v1/admin/setup"));
        var staff = setup.GetProperty("staff").EnumerateArray().ToDictionary(s => s.GetProperty("id").GetGuid());
        Assert.All(staff.Values, s => Assert.Equal(Site1, s.GetProperty("siteId").GetGuid()));
        Assert.All(setup.GetProperty("devices").EnumerateArray(), d => Assert.Equal(Site1, d.GetProperty("siteId").GetGuid()));
        Assert.DoesNotContain(other, staff.Keys);
        Assert.True(staff[own].GetProperty("canChange").GetBoolean());
        Assert.False(staff[colleague].GetProperty("canChange").GetBoolean());
        Assert.All(staff.Values.Where(s => s.GetProperty("self").GetBoolean()), s => Assert.False(s.GetProperty("canChange").GetBoolean()));

        var sites = await Browser.JsonAsync(await admin.GetAsync("/api/v1/admin/sites"));
        Assert.Equal(Site1, Assert.Single(sites.EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Another_hospitals_person_and_device_read_as_not_found_and_nothing_changes()
    {
        var admin = await SiteAdminAsync(Site1);
        var nurse = await env.NewStaffAsync("Nurse", Site2);
        var pi = await env.NewStaffAsync("PI", null);
        var (_, device) = await env.DeviceBrowserAsync(Site2, "tablet");
        var before = await StateAsync(nurse);
        foreach (var person in new[] { nurse, pi, Guid.NewGuid() })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/admin/staff/{person}/password")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await ActiveAsync(admin, person, false)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await RolesAsync(admin, person, ["Nurse"], Site1)).StatusCode); // pulling a person over
        }

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/admin/devices/{device}/revoke")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/devices/{device}/care-areas", new { careAreas = new[] { "red" } })).StatusCode);
        Assert.Equal("other_site", await CodeAsync(await PostStaffAsync(admin, ["Nurse"], Site2), HttpStatusCode.Forbidden));
        Assert.Equal("other_site", await CodeAsync(await admin.PostAsync("/api/v1/admin/enrolment-codes", new { siteId = Site2, kind = "desk" }), HttpStatusCode.Forbidden));
        Assert.Equal("other_site", await CodeAsync(
            await admin.PostAsync("/api/v1/admin/display-pairings", new { code = "123456", siteId = Site2, kind = "display" }), HttpStatusCode.Forbidden));
        Assert.Equal(before, await StateAsync(nurse));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from identity.device where id = '{device}' and revoked_at is not null"));
    }

    [Fact]
    public async Task A_hospital_admin_gives_no_admin_role_and_changes_no_admin_and_nobody_who_works_elsewhere_too()
    {
        var admin = await SiteAdminAsync(Site1);
        var (own, colleague, shared, later) = (await env.NewStaffAsync("Nurse", Site1), await env.NewStaffAsync("Admin", Site1), await env.NewStaffAsync("Nurse", Site1), await env.NewStaffAsync("Nurse", Site1));
        await Sql.ExecuteAsync(env.Database.Superuser,
            $"insert into identity.staff_role (id, staff_id, role, site_id, valid_from) values ('{Guid.NewGuid()}', '{shared}', 'Nurse', '{Site2}', now() - interval '1 year'), ('{Guid.NewGuid()}', '{later}', 'Nurse', '{Site2}', now() + interval '1 month')");

        Assert.Equal(HttpStatusCode.Forbidden, (await PostStaffAsync(admin, ["Admin"], Site1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await RolesAsync(admin, own, ["Admin"], Site1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await RolesAsync(admin, own, ["PI"], null)).StatusCode);
        Assert.Equal("other_site", await CodeAsync(await RolesAsync(admin, own, ["Nurse"], Site2), HttpStatusCode.Forbidden)); // pushing a person out
        var people = (await Browser.JsonAsync(await admin.GetAsync("/api/v1/admin/setup"))).GetProperty("staff").EnumerateArray().ToList();
        var self = people.Single(s => s.GetProperty("self").GetBoolean()).GetProperty("id").GetGuid();
        Assert.Equal("not_yourself", await CodeAsync(await admin.PostAsync($"/api/v1/admin/staff/{self}/password"), HttpStatusCode.Conflict));
        var listed = people.ToDictionary(s => s.GetProperty("id").GetGuid(), s => s.GetProperty("canChange").GetBoolean());
        Assert.Equal((true, false, false, false), (listed[own], listed[colleague], listed[shared], listed[later]));
        foreach (var person in new[] { colleague, shared, later })
        {
            Assert.Equal("central_only", await CodeAsync(await ActiveAsync(admin, person, false), HttpStatusCode.Forbidden));
            Assert.Equal("central_only", await CodeAsync(await admin.PostAsync($"/api/v1/admin/staff/{person}/password"), HttpStatusCode.Forbidden));
            Assert.Equal("central_only", await CodeAsync(await RolesAsync(admin, person, ["Nurse"], Site1), HttpStatusCode.Forbidden));
        }
    }

    [Fact]
    public async Task A_hospital_admin_has_no_second_role()
    {
        var central = await env.CentralAsync("Admin");
        Assert.Equal("invalid_roles", await CodeAsync(await PostStaffAsync(central, ["Admin", "Nurse"], Site1), HttpStatusCode.BadRequest));
    }

    /// <summary>The same limits without the server: the system role in one hospital's scope, as the server runs a hospital admin's change.</summary>
    [Theory]
    [InlineData("update identity.staff set is_active = false where id = '{other}'", "42501")]
    [InlineData("update identity.staff set is_active = false where id = '{admin}'", "42501")]
    [InlineData("update identity.staff set is_active = false where id = '{shared}'", "42501")]
    [InlineData("delete from identity.staff where id = '{own}'", "42501")]
    [InlineData("insert into identity.staff_role (id, staff_id, role, site_id, valid_from) values (gen_random_uuid(), '{own}', 'Admin', '{site1}', now())", "42501")]
    [InlineData("insert into identity.staff_role (id, staff_id, role, site_id, valid_from) values (gen_random_uuid(), '{own}', 'Admin', null, now())", "42501")]
    [InlineData("insert into identity.staff_role (id, staff_id, role, site_id, valid_from) values (gen_random_uuid(), '{own}', 'Nurse', '{site2}', now())", "42501")]
    [InlineData("insert into identity.staff_role (id, staff_id, role, site_id, valid_from) values (gen_random_uuid(), '{other}', 'Nurse', '{site1}', now())", "42501")]
    [InlineData("insert into identity.device_enrolment (id, site_id, kind, code_hash, expires_at) values (gen_random_uuid(), '{site2}', 'desk', 'x', now())", "42501")]
    [InlineData("update identity.staff_role set valid_to = now() where staff_id = '{other}'", "0")]
    [InlineData("update identity.staff_role set valid_to = now() where staff_id = '{admin}'", "0")]
    [InlineData("update identity.staff_role set valid_to = now() where staff_id = '{shared}'", "0")]
    [InlineData("update identity.staff_role set staff_id = '{other}' where staff_id = '{own}'", "42501")]
    [InlineData("update identity.staff_role set role = 'Admin' where staff_id = '{own}'", "42501")]
    [InlineData("update identity.staff_role set valid_to = now() where staff_id = '{own}'", "1")]
    [InlineData("update identity.device_enrolment set site_id = '{site2}' where code_hash = 'waiting-{own}'", "42501")]
    [InlineData("update identity.device_enrolment set site_id = '{site1}' where code_hash = 'waiting-{own}'", "1")]
    [InlineData("update identity.device_enrolment set site_id = '{site1}' where code_hash = 'taken-{own}'", "0")] // another hospital has it already
    [InlineData("update identity.device set revoked_at = now() where site_id = '{site2}'", "0")]
    [InlineData("update identity.staff set is_active = false where id = '{own}'", "1")]
    public async Task The_database_refuses_it_by_itself(string sql, string expected)
    {
        var (own, other, admin, shared) = (await env.NewStaffAsync("Nurse", Site1), await env.NewStaffAsync("Nurse", Site2), await env.NewStaffAsync("Admin", Site1), await env.NewStaffAsync("Nurse", Site1));
        await env.DeviceBrowserAsync(Site2, "tablet");
        await Sql.ExecuteAsync(env.Database.Superuser,
            $"insert into identity.staff_role (id, staff_id, role, site_id, valid_from) values ('{Guid.NewGuid()}', '{shared}', 'Nurse', '{Site2}', now() - interval '1 year')");

        await Sql.ExecuteAsync(env.Database.Superuser,
            $"insert into identity.device_enrolment (id, kind, code_hash, secret_hash, expires_at) values ('{Guid.NewGuid()}', 'display', 'waiting-{own}', 'x', now()), ('{Guid.NewGuid()}', 'display', 'taken-{own}', 'x', now())");
        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.device_enrolment set site_id = '{Site2}' where code_hash = 'taken-{own}'");
        await using var connection = new NpgsqlConnection(env.Database.System);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using var scope = new NpgsqlCommand($"select set_config('app.scope', 'site', true), set_config('app.site_id', '{Site1}', true)", connection);
        await scope.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql.Replace("{own}", $"{own}").Replace("{other}", $"{other}").Replace("{admin}", $"{admin}")
            .Replace("{shared}", $"{shared}").Replace("{site1}", $"{Site1}").Replace("{site2}", $"{Site2}"), connection);
        string got;
        try
        {
            got = (await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (PostgresException e)
        {
            got = e.SqlState;
        }

        Assert.Equal(expected, got);
    }

    private async Task<Browser> SiteAdminAsync(Guid site)
    {
        var staff = await env.NewStaffAsync("Admin", site);
        var (browser, _) = await env.DeviceBrowserAsync(site, "laptop");
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private Task<string> UserNameAsync(Guid id) => env.ScalarAsync($"select user_name from identity.staff where id = '{id}'");

    private Task<string> StateAsync(Guid id) => env.ScalarAsync(
        $"select s::text || (select string_agg(r::text, ',' order by r.id) from identity.staff_role r where r.staff_id = s.id) from identity.staff s where s.id = '{id}'");

    private static Task<HttpResponseMessage> PostStaffAsync(Browser admin, string[] roles, Guid? siteId) =>
        admin.PostAsync("/api/v1/admin/staff", new { userName = $"p.{Guid.NewGuid():N}"[..20], displayName = "Test person", roles, siteId });

    private static async Task<(Guid Id, string Password)> AddAsync(Browser admin, string[] roles, Guid? siteId)
    {
        var response = await PostStaffAsync(admin, roles, siteId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await Browser.JsonAsync(response);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("password").GetString()!);
    }

    private static Task<HttpResponseMessage> RolesAsync(Browser admin, Guid id, string[] roles, Guid? siteId) =>
        admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/staff/{id}/roles", new { roles, siteId });

    private static Task<HttpResponseMessage> ActiveAsync(Browser admin, Guid id, bool active) =>
        admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/staff/{id}/active", new { active });

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        return await Browser.CodeAsync(response);
    }
}
