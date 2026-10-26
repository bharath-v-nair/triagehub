using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// ADR 0015 B9: a partial search returns only patients with an arrival at the user's site; another site's patient comes
/// back only on an exact UHID or exact full phone, masked, and every search is audited without the query text.
/// The fake eHealth directory (<c>IPatientDirectory</c>) holds two synthetic people.
/// </summary>
public sealed class PatientSearchTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string DirectoryUhid = "SYN-KL-0001";

    private async Task<(Browser Browser, Guid Staff)> DeskAsync(Guid site, string role = "DEO", ApiFactory? api = null)
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, "desk", api);
        var staff = await env.NewStaffAsync(role, site);
        await browser.SignInAsync(SessionEnvironment.UserName(staff));
        return (browser, staff);
    }

    private static async Task<(Guid PatientId, string Name, string Phone, string Uhid)> RegisterAsync(Browser desk)
    {
        var tag = Guid.NewGuid().ToString("N");
        var name = $"Zq{tag[..6]} Menon";
        var phone = $"0{Random.Shared.NextInt64(100_000_000, 999_999_999)}";
        var uhid = $"SYN-S-{Random.Shared.Next(100000, 999999)}";
        var patientId = Guid.CreateVersion7();
        var response = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals",
            RegistrationTests.Register(newPatient: RegistrationTests.Known(name, phone, "Synthetic Road", uhid), patientId: patientId), activity: true);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (patientId, name, phone, uhid);
    }

    private static async Task<JsonElement> SearchAsync(Browser browser, string q)
    {
        var response = await browser.GetAsync($"/api/v1/patients/search?q={Uri.EscapeDataString(q)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    private static JsonElement[] Items(JsonElement result) => [.. result.GetProperty("items").EnumerateArray()];

    [Fact]
    public async Task A_partial_search_finds_this_sites_patients_in_full()
    {
        var (desk, _) = await DeskAsync(SessionEnvironment.Site1);
        var (id, name, _, uhid) = await RegisterAsync(desk);

        var item = Assert.Single(Items(await SearchAsync(desk, name[..6])), i => i.GetProperty("patientId").GetGuid() == id);

        Assert.Equal(name, item.GetProperty("name").GetString());
        Assert.Equal(uhid, item.GetProperty("uhid").GetString());
        Assert.Equal("local", item.GetProperty("source").GetString());
        Assert.False(item.GetProperty("masked").GetBoolean());
    }

    [Fact]
    public async Task Search_never_crosses_sites_on_a_partial_name_or_partial_phone()
    {
        var (site1, _) = await DeskAsync(SessionEnvironment.Site1);
        var (site2, _) = await DeskAsync(SessionEnvironment.Site2);
        var (id, name, phone, uhid) = await RegisterAsync(site2);

        foreach (var q in new[] { name, name[..7], name.Split(' ')[0], phone[^6..], uhid[..8], phone[..9] })
        {
            Assert.DoesNotContain(Items(await SearchAsync(site1, q)), i => i.GetProperty("patientId").GetGuid() == id);
        }
    }

    [Fact]
    public async Task An_exact_uhid_or_full_phone_finds_the_other_sites_patient_masked()
    {
        var (site1, _) = await DeskAsync(SessionEnvironment.Site1);
        var (site2, _) = await DeskAsync(SessionEnvironment.Site2);
        var (id, name, phone, uhid) = await RegisterAsync(site2);

        foreach (var q in new[] { uhid, uhid.ToLowerInvariant(), phone, $"+91 {phone[..5]} {phone[5..]}" })
        {
            var item = Assert.Single(Items(await SearchAsync(site1, q)), i => i.GetProperty("patientId").GetGuid() == id);
            Assert.True(item.GetProperty("masked").GetBoolean());
            Assert.Equal($"{name[0]}. M.", item.GetProperty("name").GetString());
            Assert.Equal("40-49", item.GetProperty("ageBand").GetString());
            Assert.False(item.TryGetProperty("phone", out _));
            Assert.DoesNotContain(name, item.ToString());
            Assert.DoesNotContain(phone, item.ToString());
        }
    }

    [Fact]
    public async Task Every_search_and_every_exact_lookup_is_audited_without_the_query()
    {
        var (site1, staff) = await DeskAsync(SessionEnvironment.Site1);
        var (site2, _) = await DeskAsync(SessionEnvironment.Site2);
        var (id, name, _, uhid) = await RegisterAsync(site2);
        var before = await env.ScalarAsync("select count(*) from audit.audit_log where action = 'patient.search'");

        await SearchAsync(site1, name[..6]);
        await SearchAsync(site1, uhid);

        Assert.Equal(long.Parse(before) + 2, long.Parse(await env.ScalarAsync("select count(*) from audit.audit_log where action = 'patient.search'")));
        Assert.Equal("1", await env.ScalarAsync(
            $"select count(*) from audit.audit_log where action = 'patient.exact_lookup' and actor_id = '{staff}' and entity_id = '{id}' and site_id = '{SessionEnvironment.Site1}'"));
        Assert.Equal("0", await env.ScalarAsync(
            $"select count(*) from audit.audit_log where action like 'patient.%' and (after::text ilike '%{uhid}%' or after::text ilike '%{name[..6]}%')"));
    }

    [Fact]
    public async Task A_failed_exact_lookup_is_audited_too()
    {
        var (site1, staff) = await DeskAsync(SessionEnvironment.Site1);

        await SearchAsync(site1, "SYN-NONE-000000");

        Assert.Equal("1", await env.ScalarAsync(
            $"select count(*) from audit.audit_log where action = 'patient.exact_lookup' and actor_id = '{staff}' and entity_id is null and after->>'matches' = '0'"));
    }

    [Fact]
    public async Task The_directory_adds_ehealth_matches_and_registration_can_go_on_without_it()
    {
        var (desk, _) = await DeskAsync(SessionEnvironment.Site1);

        var byUhid = Items(await SearchAsync(desk, DirectoryUhid));
        var byName = Items(await SearchAsync(desk, "Varma"));
        using var slow = env.Create(new Dictionary<string, string> { ["Directory:FakeDelayMs"] = "1500", ["Directory:TimeoutMs"] = "100" });
        var (slowDesk, _) = await DeskAsync(SessionEnvironment.Site1, api: slow);
        var (id, name, _, _) = await RegisterAsync(slowDesk);
        var timedOut = await SearchAsync(slowDesk, name[..6]);

        var match = Assert.Single(byUhid);
        Assert.Equal("ehealth", match.GetProperty("source").GetString());
        Assert.Equal(DirectoryUhid, match.GetProperty("uhid").GetString());
        Assert.Contains(byName, i => i.GetProperty("uhid").GetString() == DirectoryUhid);
        Assert.False(timedOut.GetProperty("directoryAvailable").GetBoolean());
        Assert.Contains(Items(timedOut), i => i.GetProperty("patientId").GetGuid() == id);
    }

    [Theory]
    [InlineData("ab", HttpStatusCode.BadRequest)]
    [InlineData("Doctor", HttpStatusCode.OK)]
    [InlineData("Nurse", HttpStatusCode.OK)]
    [InlineData("HospitalManager", HttpStatusCode.Forbidden)]
    public async Task Search_needs_three_characters_and_a_clinical_or_desk_role(string roleOrQuery, HttpStatusCode expected)
    {
        var role = roleOrQuery.Length > 2 ? roleOrQuery : "DEO";
        var (browser, _) = await DeskAsync(SessionEnvironment.Site1, role);

        var response = await browser.GetAsync($"/api/v1/patients/search?q={(roleOrQuery.Length > 2 ? "abcd" : roleOrQuery)}");

        Assert.Equal(expected, response.StatusCode);
    }
}
